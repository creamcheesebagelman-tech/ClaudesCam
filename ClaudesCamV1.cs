// ClaudesCam v1 - handheld camera for gorilla tag
//
// grab it with grip, both grips to resize. X = wrist menu, hold Y = bring it back.
// stick up/down zooms while you hold it. F6 toggles the whole thing on the pc.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UImage = UnityEngine.UI.Image;
using UText = UnityEngine.UI.Text;

namespace ClaudesCam
{
    [BepInPlugin("com.yourname.claudescam", "ClaudesCam", "1.0.0")]
    public class Plugin : BaseUnityPlugin
    {
        enum CamMode { Handheld, FirstPerson, ThirdPerson }
        enum Weather { Game, Clear, Cloudy, Fog, Rain, Storm, Snow }

        const float MinScale = 1f, MaxScale = 4f;
        const int MaxSpots = 4;
        const float FollowNear = 1.0f, FollowFar = 2.5f;
        const float RecallHold = 2f;

        // sizes at scale 1, +z = lens, -z = screen
        const float W = 0.20f, H = 0.14f, D = 0.07f;
        const float Back = -D / 2f, Front = D / 2f;
        const float ScreenW = 0.17f, ScreenH = 0.0956f;
        const float UiUnit = 0.0001f; // 0.1mm per canvas unit
        static readonly Vector3 ScreenPos = new Vector3(0f, -0.004f, Back);
        static readonly Vector3 GrabBox = new Vector3(0.13f, 0.095f, 0.075f);

        static readonly Vector2 MenuSize = new Vector2(2400f, 1700f);

        static readonly Color Graphite = new Color(0.10f, 0.10f, 0.12f);
        static readonly Color Panel = new Color(0.17f, 0.17f, 0.20f);
        static readonly Color Rubber = new Color(0.06f, 0.06f, 0.07f);
        static readonly Color Steel = new Color(0.55f, 0.57f, 0.62f);
        static readonly Color Cyan = new Color(0.10f, 0.95f, 1.00f);
        static readonly Color Glass = new Color(0.04f, 0.10f, 0.22f);
        static readonly Color TileIdle = new Color(0.10f, 0.10f, 0.14f, 0.75f);
        static readonly Color TileActive = new Color(0.05f, 0.45f, 0.52f, 0.85f);

        ConfigEntry<float> fov, thirdPersonDist, pokeOffset, grabReach, size, dollyLength;
        ConfigEntry<int> smoothing, dayStep, eveningStep, nightStep;
        ConfigEntry<bool> previewOn, monitorOn, fingerDots, stickZoom, hideFace, haptics;

        CamMode mode = CamMode.Handheld;
        bool camOn = true, selfie, menuOpen, follow;
        int tab; // camera / world / players

        GameObject prop;
        Transform lens, selfieLens, leftHand, rightHand, leftFinger, rightFinger;
        GameObject leftDot, rightDot;
        UText status;
        Material recLight;
        Camera monitorCam, previewCam;
        Behaviour cinemachine;
        int seeMeMask, monitorMaskBefore;
        RenderTexture previewRT;

        Transform heldBy, stretchHand;
        Vector3 holdPos;
        Quaternion holdRot;
        float stretchStartDist, stretchStartSize;
        bool leftGripWas, rightGripWas;
        float lastPoke, yHeld;
        Vector3 followVel;

        readonly List<Vector3> spotPos = new List<Vector3>();
        readonly List<Quaternion> spotRot = new List<Quaternion>();
        readonly List<GameObject> spotMarkers = new List<GameObject>();
        LineRenderer spotLine;
        bool playing;
        float playT;

        static readonly string[] TimeNames = { "GAME", "DAY", "EVENING", "NIGHT" };
        int timeChoice;
        object dayNight;
        MethodInfo setOverride, handleWeather;
        FieldInfo overrideIndexField, overrideWeatherField, overrideWeatherTypeField;
        PropertyInfo timeName;
        object noWeather, rainWeather;
        bool lookedForDayNight;

        Weather weather = Weather.Game;
        ParticleSystem rainFx, snowFx;
        bool fogSaved, oldFog;
        Color oldFogColor;
        float oldFogDensity;
        FogMode oldFogMode;

        RectTransform menu;
        readonly GameObject[] tabPages = new GameObject[3];

        class Person { public string key, name; public List<AudioSource> voice = new List<AudioSource>(); }
        readonly List<Person> people = new List<Person>();
        readonly HashSet<string> muted = new HashSet<string>();
        float nextPeopleScan;
        Type rigType;

        MethodInfo vibrate;

        FieldInfo leftStick, rightStick;

        readonly List<Renderer> faceBits = new List<Renderer>();
        float nextFaceScan;
        bool faceHidden;
        static Font font;

        class TopButton { public Transform cap; public Vector3 rest; public Action press; }
        readonly List<TopButton> topButtons = new List<TopButton>();

        class Tile
        {
            public int tab; // -1 for the tab buttons
            public Vector2 center, half;
            public UImage bg;
            public UText value;
            public Action press;
            public Func<string> text;
            public Func<bool> active;
        }
        readonly List<Tile> tiles = new List<Tile>();

        void Awake()
        {
            fov = Config.Bind("Camera", "FieldOfView", 90f, "Field of view");
            thirdPersonDist = Config.Bind("Camera", "ThirdPersonDistance", 1.5f, "How far behind you third person sits");
            smoothing = Config.Bind("Camera", "Smoothing", 1, "0 low, 1 medium, 2 high");
            size = Config.Bind("Camera", "PropScale", 3f, "Camera size (1-4). Saved when you resize it in game.");
            dollyLength = Config.Bind("Camera", "DollySeconds", 8f, "How long a dolly shot takes");
            stickZoom = Config.Bind("Camera", "StickZoom", true, "Zoom with the thumbstick");
            haptics = Config.Bind("Hands", "Haptics", true, "Little controller buzz on presses, grabs and recalls");
            hideFace = Config.Bind("Camera", "HideFaceCosmetics", false,
                "Hide your head/face cosmetics from the first person camera only. You and everyone else still see them.");
            previewOn = Config.Bind("Camera", "PreviewScreen", true, "Live picture on the back screen. Turn off if your headset view freezes.");
            monitorOn = Config.Bind("Camera", "MonitorView", true, "Send the camera view to your monitor");
            grabReach = Config.Bind("Hands", "GrabReach", 0.12f, "How far from the camera you can grab it (meters)");
            pokeOffset = Config.Bind("Hands", "PokeOffset", 0.08f, "Only used if the game's finger pokers aren't found");
            fingerDots = Config.Bind("Hands", "ShowFingertips", true, "Little dot on your fingertip near the camera or menu");
            dayStep = Config.Bind("TimeOfDay", "DayIndex", 3, "Time of day step used for DAY (check the log for the range)");
            eveningStep = Config.Bind("TimeOfDay", "EveningIndex", 6, "Step used for EVENING");
            nightStep = Config.Bind("TimeOfDay", "NightIndex", 0, "Step used for NIGHT");
        }

        void LateUpdate()
        {
            if (GorillaTagger.Instance == null || Camera.main == null) return;
            Transform head = Camera.main.transform;
            leftHand = GorillaTagger.Instance.leftHandTransform;
            rightHand = GorillaTagger.Instance.rightHandTransform;

            if (prop == null) Build(head);

            Keys(head);
            ApplyTime();
            UpdateWeather(head);
            ShowEverything(camOn);
            if (!camOn) return;

            var input = ControllerInputPoller.instance;
            menuOpen = input != null && input.leftControllerPrimaryButton;

            if (input != null)
            {
                Grip(leftHand, input.leftGrab, ref leftGripWas);
                Grip(rightHand, input.rightGrab, ref rightGripWas);

                if (input.leftControllerSecondaryButton)
                {
                    yHeld += Time.deltaTime;
                    if (yHeld >= RecallHold) { Recall(head); Buzz(true, 0.6f, 0.12f); yHeld = -999f; }
                }
                else yHeld = 0f;

                if (stickZoom.Value && heldBy != null && stretchHand == null) StickZoom(input);
            }

            if (heldBy != null)
            {
                playing = false;
                prop.transform.rotation = heldBy.rotation * holdRot;
                if (stretchHand != null) Stretch();
                else prop.transform.position = heldBy.TransformPoint(holdPos);
            }
            else if (playing) PlayDolly();
            else if (follow) Follow(head);

            PlaceMenu(head);

            Vector3 lTip = Fingertip(leftFinger, leftHand);
            Vector3 rTip = Fingertip(rightFinger, rightHand);
            if (leftHand != heldBy && leftHand != stretchHand) Poke(lTip, false);
            if (rightHand != heldBy && rightHand != stretchHand) Poke(rTip, true);
            MoveDot(leftDot, lTip);
            MoveDot(rightDot, rTip);

            if (Time.time >= nextPeopleScan && (muted.Count > 0 || (menuOpen && tab == 2))) ScanPeople();
            HoldMutes();

            MoveCameras(head);
            Refresh();
        }

        // grabbing / stretching

        float Scale => prop != null ? prop.transform.localScale.x : size.Value;

        float DistToProp(Vector3 p)
        {
            Vector3 local = prop.transform.InverseTransformPoint(p);
            Vector3 nearest = Vector3.Max(-GrabBox, Vector3.Min(GrabBox, local));
            return Vector3.Distance(p, prop.transform.TransformPoint(nearest));
        }

        void Grip(Transform hand, bool down, ref bool wasDown)
        {
            if (hand == null) return;
            bool pressed = down && !wasDown, released = !down && wasDown;
            wasDown = down;

            if (pressed && DistToProp(hand.position) < grabReach.Value)
            {
                if (heldBy == null)
                {
                    heldBy = hand;
                    SaveHoldOffset();
                    Buzz(hand == leftHand, 0.35f, 0.05f);
                }
                else if (hand != heldBy && stretchHand == null)
                {
                    stretchHand = hand;
                    Buzz(true, 0.25f, 0.05f);
                    Buzz(false, 0.25f, 0.05f);
                    stretchStartDist = Mathf.Max(0.05f, Vector3.Distance(heldBy.position, hand.position));
                    stretchStartSize = Scale;
                }
            }

            if (!released) return;
            if (hand == stretchHand) StopStretch();
            else if (hand == heldBy)
            {
                if (stretchHand != null)
                {
                    var other = stretchHand;
                    StopStretch();
                    heldBy = other;
                    SaveHoldOffset();
                }
                else
                {
                    heldBy = null;
                    followVel = Vector3.zero;
                }
            }
        }

        void SaveHoldOffset()
        {
            holdPos = heldBy.InverseTransformPoint(prop.transform.position);
            holdRot = Quaternion.Inverse(heldBy.rotation) * prop.transform.rotation;
        }

        void Stretch()
        {
            float k = Vector3.Distance(heldBy.position, stretchHand.position) / stretchStartDist;
            prop.transform.localScale = Vector3.one * Mathf.Clamp(stretchStartSize * k, MinScale, MaxScale);
            prop.transform.position = (heldBy.position + stretchHand.position) * 0.5f;
        }

        void StopStretch()
        {
            stretchHand = null;
            size.Value = Scale;
            if (heldBy != null) SaveHoldOffset();
        }

        // poking

        static Transform GameFinger(string field)
        {
            var f = typeof(GorillaTagger).GetField(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            object v = f?.GetValue(GorillaTagger.Instance);
            if (v is GameObject go) return go.transform;
            return (v as Component)?.transform;
        }

        Vector3 Fingertip(Transform finger, Transform hand)
        {
            if (finger != null) return finger.position;
            if (hand != null) return hand.position + hand.forward * pokeOffset.Value;
            return Vector3.one * 99999f;
        }

        void Poke(Vector3 tip, bool isRight)
        {
            if (Time.time - lastPoke < 0.35f) return;

            Vector3 p = prop.transform.InverseTransformPoint(tip);
            foreach (var b in topButtons)
            {
                Vector3 d = p - b.cap.localPosition;
                Vector3 half = b.rest * 0.5f + new Vector3(0.008f, 0.012f, 0.008f);
                if (Mathf.Abs(d.x) < half.x && Mathf.Abs(d.y) < half.y && Mathf.Abs(d.z) < half.z)
                {
                    lastPoke = Time.time;
                    b.press();
                    Buzz(!isRight, 0.4f, 0.04f);
                    StartCoroutine(Squish(b));
                    return;
                }
            }

            // menu is on the left hand so only the right finger counts
            if (!menuOpen || !isRight) return;
            Vector3 m = menu.InverseTransformPoint(tip);
            if (Mathf.Abs(m.z) > 300f) return; // ~3cm

            foreach (var t in tiles)
            {
                if (t.tab != -1 && t.tab != tab) continue;
                if (Mathf.Abs(m.x - t.center.x) < t.half.x && Mathf.Abs(m.y - t.center.y) < t.half.y)
                {
                    lastPoke = Time.time;
                    t.press();
                    Buzz(false, 0.3f, 0.03f);
                    StartCoroutine(Flash(t));
                    return;
                }
            }
        }

        IEnumerator Squish(TopButton b)
        {
            b.cap.localScale = new Vector3(b.rest.x, b.rest.y * 0.35f, b.rest.z);
            yield return new WaitForSeconds(0.15f);
            b.cap.localScale = b.rest;
        }

        IEnumerator Flash(Tile t)
        {
            t.bg.color = new Color(0.6f, 0.95f, 1f, 0.95f);
            yield return new WaitForSeconds(0.12f);
            t.bg.color = t.active() ? TileActive : TileIdle;
        }

        void MoveDot(GameObject dot, Vector3 tip)
        {
            if (dot == null) return;
            bool nearMenu = menuOpen && Vector3.Distance(tip, menu.position) < 0.25f;
            bool show = fingerDots.Value && (DistToProp(tip) < 0.15f || nearMenu);
            if (dot.activeSelf != show) dot.SetActive(show);
            if (show) dot.transform.position = tip;
        }

        // haptics

        void Buzz(bool left, float strength, float seconds)
        {
            if (!haptics.Value || GorillaTagger.Instance == null) return;
            if (vibrate == null)
                vibrate = typeof(GorillaTagger).GetMethod("StartVibration", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                                                          null, new[] { typeof(bool), typeof(float), typeof(float) }, null);
            try { vibrate?.Invoke(GorillaTagger.Instance, new object[] { left, strength, seconds }); } catch { }
        }

        // muting
        // local only, just mutes their voice source on our end

        void ScanPeople()
        {
            nextPeopleScan = Time.time + 1.5f;
            people.Clear();

            if (rigType == null) rigType = typeof(GorillaTagger).Assembly.GetType("VRRig");
            if (rigType == null) return;
            var mine = typeof(GorillaTagger).GetField("offlineVRRig", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                                            ?.GetValue(GorillaTagger.Instance) as Component;

            foreach (var o in UnityEngine.Object.FindObjectsByType(rigType, FindObjectsSortMode.None))
            {
                var rig = o as Component;
                if (!rig || rig == mine || !rig.gameObject.activeInHierarchy) continue;

                object owner = Get(rig, "OwningNetPlayer") ?? Get(rig, "Creator");
                if (owner == null) continue; // pooled rig, nobody in it
                if (Get(owner, "IsLocal") is bool me && me) continue;

                string name = (Get(owner, "SanitizedNickName") ?? Get(owner, "NickName"))?.ToString();
                string id = Get(owner, "UserId")?.ToString();
                if (string.IsNullOrEmpty(name)) name = "PLAYER";

                var person = new Person { key = string.IsNullOrEmpty(id) ? name : id, name = name };
                if (Get(rig, "voiceAudio") is AudioSource va && va) person.voice.Add(va);
                foreach (var c in rig.GetComponentsInChildren<Component>(true))
                {
                    if (!c || c.GetType().Name != "Speaker") continue;
                    var a = c.GetComponent<AudioSource>();
                    if (a && !person.voice.Contains(a)) person.voice.Add(a);
                }
                people.Add(person);
                if (people.Count >= 9) break;
            }
        }

        static object Get(object o, string name)
        {
            var t = o.GetType();
            const BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var prop = t.GetProperty(name, f);
            if (prop != null) { try { return prop.GetValue(o, null); } catch { return null; } }
            return t.GetField(name, f)?.GetValue(o);
        }

        string PersonText(int slot)
        {
            if (slot >= people.Count) return "-";
            var p = people[slot];
            string name = p.name.Length > 12 ? p.name.Substring(0, 12) : p.name;
            if (p.voice.Count == 0) return name + "\nNO VOICE";
            return name + (muted.Contains(p.key) ? "\nMUTED" : "\ntap to mute");
        }

        bool IsMuted(int slot) => slot < people.Count && muted.Contains(people[slot].key);

        void ToggleMute(int slot)
        {
            if (slot >= people.Count) return;
            var p = people[slot];
            bool mute = !muted.Contains(p.key);
            if (mute) muted.Add(p.key); else muted.Remove(p.key);
            foreach (var a in p.voice) if (a) a.mute = mute;
        }

        // only force mute ON, so scoreboard mutes from the game still work
        void HoldMutes()
        {
            if (muted.Count == 0) return;
            foreach (var p in people)
                if (muted.Contains(p.key))
                    foreach (var a in p.voice) if (a && !a.mute) a.mute = true;
        }

        // zoom / follow / dolly

        Vector2 Stick(object poller, ref FieldInfo cache, string name)
        {
            if (cache == null)
                cache = poller.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (cache != null && cache.FieldType == typeof(Vector2)) return (Vector2)cache.GetValue(poller);
            return Vector2.zero;
        }

        void StickZoom(ControllerInputPoller input)
        {
            Vector2 s = heldBy == leftHand
                ? Stick(input, ref leftStick, "leftControllerPrimary2DAxis")
                : Stick(input, ref rightStick, "rightControllerPrimary2DAxis");
            // left/right is turning
            if (Mathf.Abs(s.y) > 0.3f && Mathf.Abs(s.y) > Mathf.Abs(s.x))
                Zoom(-s.y * 45f * Time.deltaTime);
        }

        void Follow(Transform head)
        {
            Vector3 me = head.position - Vector3.up * 0.25f;
            Vector3 away = prop.transform.position - me;
            if (away.sqrMagnitude < 0.0001f) away = -head.forward;

            Vector3 goal = me + away.normalized * Mathf.Clamp(away.magnitude, FollowNear, FollowFar);
            goal.y = Mathf.Lerp(goal.y, me.y + 0.35f, 0.5f);

            // dont let it end up behind a wall
            Vector3 dir = (goal - me).normalized;
            if (Physics.Linecast(me + dir * 0.4f, goal, out RaycastHit hit, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                goal = hit.point - dir * 0.2f;

            prop.transform.position = Vector3.SmoothDamp(prop.transform.position, goal, ref followVel, 0.6f);

            Vector3 look = me - prop.transform.position;
            if (look.sqrMagnitude > 0.0001f)
            {
                var want = Quaternion.LookRotation(selfie ? -look : look, Vector3.up);
                prop.transform.rotation = Quaternion.Slerp(prop.transform.rotation, want, 1f - Mathf.Exp(-3f * Time.deltaTime));
            }
        }

        void AddSpot()
        {
            if (spotPos.Count >= MaxSpots) return;
            spotPos.Add(prop.transform.position);
            spotRot.Add(prop.transform.rotation);
            spotMarkers.Add(SpotMarker(prop.transform.position, prop.transform.rotation, spotPos.Count));
            UpdateSpotLine();
        }

        void ClearSpots()
        {
            playing = false;
            foreach (var m in spotMarkers) if (m) Destroy(m);
            spotMarkers.Clear();
            spotPos.Clear();
            spotRot.Clear();
            UpdateSpotLine();
        }

        void PlayOrStop()
        {
            if (playing) { playing = false; return; }
            if (spotPos.Count < 2) return;
            heldBy = null;
            stretchHand = null;
            playT = 0f;
            playing = true;
        }

        void PlayDolly()
        {
            playT += Time.deltaTime / Mathf.Max(1f, dollyLength.Value);
            float u = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(playT));
            int segs = spotPos.Count - 1;
            int i = Mathf.Min(Mathf.FloorToInt(u * segs), segs - 1);
            float t = u * segs - i;

            Vector3 a = spotPos[Mathf.Max(i - 1, 0)];
            Vector3 b = spotPos[i];
            Vector3 c = spotPos[i + 1];
            Vector3 d = spotPos[Mathf.Min(i + 2, spotPos.Count - 1)];
            prop.transform.position = Spline(a, b, c, d, t);
            prop.transform.rotation = Quaternion.Slerp(spotRot[i], spotRot[i + 1], Mathf.SmoothStep(0f, 1f, t));

            if (playT >= 1f) playing = false;
        }

        // catmull-rom
        static Vector3 Spline(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float t)
        {
            float t2 = t * t, t3 = t2 * t;
            return 0.5f * (2f * b + (c - a) * t + (2f * a - 5f * b + 4f * c - d) * t2 + (3f * b - a - 3f * c + d) * t3);
        }

        void UpdateSpotLine()
        {
            if (!spotLine) return;
            spotLine.positionCount = spotPos.Count;
            for (int i = 0; i < spotPos.Count; i++) spotLine.SetPosition(i, spotPos[i]);
        }

        // time of day + weather
        // BetterDayNightManager has local overrides for both (overrideIndex, overrideWeather).
        // stay away from the *Networked / *RPC methods, those go to the server

        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        bool FindDayNight()
        {
            if (lookedForDayNight) return dayNight != null;

            Type type = null;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                if ((type = asm.GetType("BetterDayNightManager")) != null) break;
            if (type == null) { lookedForDayNight = true; Logger.LogWarning("BetterDayNightManager not found"); return false; }

            dayNight = type.GetField("instance", Any | BindingFlags.Static)?.GetValue(null);
            if (dayNight == null) return false; // not spawned yet
            lookedForDayNight = true;

            setOverride = LocalMethod(type, "SetOverrideIndex", typeof(int));
            overrideIndexField = type.GetField("overrideIndex", Any);
            overrideWeatherField = type.GetField("overrideWeather", Any);
            overrideWeatherTypeField = type.GetField("overrideWeatherType", Any);
            timeName = type.GetProperty("currentTimeOfDay", Any);

            if (overrideWeatherTypeField != null)
            {
                var wt = overrideWeatherTypeField.FieldType;
                handleWeather = LocalMethod(type, "HandleFixedWeather", wt);
                foreach (var n in Enum.GetNames(wt))
                {
                    if (n == "None" || n == "Clear") noWeather = Enum.Parse(wt, n);
                    if (n.StartsWith("Rain")) rainWeather = Enum.Parse(wt, n);
                }
                Logger.LogInfo("game weather types: " + string.Join(", ", Enum.GetNames(wt)));
            }

            Logger.LogInfo($"day/night hooked up: time override {(setOverride != null || overrideIndexField != null ? "ok" : "MISSING")}, " +
                           $"weather override {(overrideWeatherField != null && noWeather != null ? "ok" : "MISSING")}, " +
                           $"game rain {(rainWeather != null ? "ok" : "none")}");
            return true;
        }

        static MethodInfo LocalMethod(Type type, string name, Type arg)
        {
            if (name.Contains("Networked") || name.Contains("RPC")) return null;
            return type.GetMethod(name, Any, null, new[] { arg }, null);
        }

        int TimeStep() => timeChoice == 1 ? dayStep.Value : timeChoice == 2 ? eveningStep.Value : timeChoice == 3 ? nightStep.Value : -1;

        void PickTime(int choice)
        {
            timeChoice = choice;
            if (!FindDayNight()) return;
            SetTimeOverride(TimeStep());
            if (choice != 0) StartCoroutine(LogTimeName());
        }

        IEnumerator LogTimeName()
        {
            yield return new WaitForSeconds(0.5f);
            if (timeName != null)
                Logger.LogInfo($"time set to step {TimeStep()}, game calls it: {timeName.GetValue(dayNight, null)}");
        }

        void SetTimeOverride(int step)
        {
            try
            {
                if (setOverride != null) setOverride.Invoke(dayNight, new object[] { step });
                else overrideIndexField?.SetValue(dayNight, step);
            }
            catch (Exception e)
            {
                Logger.LogWarning("couldn't set time of day: " + (e.InnerException?.Message ?? e.Message));
                timeChoice = 0;
            }
        }

        // joining a room etc can reset it
        void ApplyTime()
        {
            if (timeChoice == 0 || !FindDayNight() || overrideIndexField == null) return;
            if ((int)overrideIndexField.GetValue(dayNight) != TimeStep()) SetTimeOverride(TimeStep());
        }

        // weather
        // rain uses the game's rain, storm adds ours on top. fog/snow/clouds are ours

        object GameWeatherFor(Weather w)
        {
            if (w == Weather.Rain || w == Weather.Storm) return rainWeather ?? noWeather;
            return noWeather;
        }

        void PickWeather(Weather w)
        {
            weather = w;

            bool ourRain = w == Weather.Storm || (w == Weather.Rain && rainWeather == null);
            SetParticles(rainFx, ourRain, w == Weather.Storm ? 3500f : 1500f);
            SetParticles(snowFx, w == Weather.Snow, 300f);

            switch (w)
            {
                case Weather.Cloudy: SetFog(new Color(0.62f, 0.65f, 0.70f), 0.012f); break;
                case Weather.Fog:    SetFog(new Color(0.70f, 0.72f, 0.75f), 0.06f); break;
                case Weather.Rain:   SetFog(new Color(0.50f, 0.55f, 0.62f), 0.018f); break;
                case Weather.Storm:  SetFog(new Color(0.30f, 0.33f, 0.40f), 0.035f); break;
                case Weather.Snow:   SetFog(new Color(0.85f, 0.88f, 0.92f), 0.025f); break;
                default:             RestoreFog(); break;
            }

            if (!FindDayNight() || overrideWeatherField == null) return;
            try
            {
                if (w == Weather.Game)
                {
                    overrideWeatherField.SetValue(dayNight, false);
                    return;
                }
                var target = GameWeatherFor(w);
                if (target == null) return;
                overrideWeatherField.SetValue(dayNight, true);
                overrideWeatherTypeField.SetValue(dayNight, target);
                handleWeather?.Invoke(dayNight, new[] { target });
            }
            catch (Exception e)
            {
                Logger.LogWarning("couldn't change the game's weather: " + (e.InnerException?.Message ?? e.Message));
            }
        }

        void UpdateWeather(Transform head)
        {
            if (weather != Weather.Game && overrideWeatherField != null && dayNight != null)
            {
                var target = GameWeatherFor(weather);
                if (target != null && (!(bool)overrideWeatherField.GetValue(dayNight) ||
                                       !Equals(overrideWeatherTypeField.GetValue(dayNight), target)))
                {
                    overrideWeatherField.SetValue(dayNight, true);
                    overrideWeatherTypeField.SetValue(dayNight, target);
                }
            }

            if (rainFx && rainFx.isPlaying) rainFx.transform.position = head.position + Vector3.up * 8f;
            if (snowFx && snowFx.isPlaying) snowFx.transform.position = head.position + Vector3.up * 5f;
        }

        void SetParticles(ParticleSystem fx, bool on, float rate)
        {
            if (!fx) return;
            var em = fx.emission;
            em.rateOverTime = rate;
            if (on && !fx.isPlaying) fx.Play();
            if (!on && fx.isPlaying) fx.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        void SetFog(Color color, float density)
        {
            if (!fogSaved)
            {
                fogSaved = true;
                oldFog = RenderSettings.fog;
                oldFogColor = RenderSettings.fogColor;
                oldFogDensity = RenderSettings.fogDensity;
                oldFogMode = RenderSettings.fogMode;
            }
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = color;
            RenderSettings.fogDensity = density;
        }

        void RestoreFog()
        {
            if (!fogSaved) return;
            RenderSettings.fog = oldFog;
            RenderSettings.fogColor = oldFogColor;
            RenderSettings.fogDensity = oldFogDensity;
            RenderSettings.fogMode = oldFogMode;
        }

        ParticleSystem MakeWeatherFx(string name, bool snow)
        {
            var go = new GameObject(name);
            DontDestroyOnLoad(go);
            var fx = go.AddComponent<ParticleSystem>();
            fx.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = fx.main;
            main.loop = true;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = snow ? 2000 : 5000;
            main.startLifetime = snow ? 7f : 1.3f;
            main.startSpeed = 0f;
            main.startSize = snow ? 0.04f : 0.015f;
            main.startColor = snow ? new Color(1f, 1f, 1f) : new Color(0.72f, 0.78f, 0.88f);

            var shape = fx.shape;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(24f, 0.5f, 24f);

            // unity wants all 3 axes in the same curve mode
            var vel = fx.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.World;
            vel.x = snow ? new ParticleSystem.MinMaxCurve(-0.4f, 0.4f) : new ParticleSystem.MinMaxCurve(-0.2f, 0.2f);
            vel.y = snow ? new ParticleSystem.MinMaxCurve(-1.4f, -0.9f) : new ParticleSystem.MinMaxCurve(-15f, -12f);
            vel.z = snow ? new ParticleSystem.MinMaxCurve(-0.4f, 0.4f) : new ParticleSystem.MinMaxCurve(-0.2f, 0.2f);

            // kill drops on hit so it doesnt rain inside
            var col = fx.collision;
            col.enabled = true;
            col.type = ParticleSystemCollisionType.World;
            col.mode = ParticleSystemCollisionMode.Collision3D;
            col.quality = ParticleSystemCollisionQuality.Low;
            col.lifetimeLoss = 1f;

            var r = go.GetComponent<ParticleSystemRenderer>();
            r.material = MakeMaterial(main.startColor.color, false, false);
            if (snow)
            {
                var tmp = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                r.renderMode = ParticleSystemRenderMode.Mesh;
                r.mesh = tmp.GetComponent<MeshFilter>().sharedMesh;
                Destroy(tmp);
            }
            else
            {
                r.renderMode = ParticleSystemRenderMode.Stretch;
                r.lengthScale = 0f;
                r.velocityScale = 0.05f;
            }
            return fx;
        }

        // actions

        void Recall(Transform head)
        {
            heldBy = null;
            stretchHand = null;
            playing = false;
            follow = false;
            followVel = Vector3.zero;

            Vector3 fwd = Vector3.ProjectOnPlane(head.forward, Vector3.up).normalized;
            if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
            prop.transform.position = head.position + fwd * (0.3f + 0.12f * Scale) - Vector3.up * 0.15f;
            prop.transform.rotation = Quaternion.LookRotation(fwd, Vector3.up);
            SnapCameras(head);
        }

        void NextMode() => mode = (CamMode)(((int)mode + 1) % 3);
        void Zoom(float by) => fov.Value = Mathf.Clamp(fov.Value + by, 30f, 130f);

        string ModeName()
        {
            if (mode == CamMode.FirstPerson) return "FIRST PERSON";
            if (mode == CamMode.ThirdPerson) return "THIRD PERSON";
            return selfie ? "SELFIE" : "HANDHELD";
        }

        void Keys(Transform head)
        {
            var kb = Keyboard.current;
            if (kb == null) return;
            if (kb.f6Key.wasPressedThisFrame) camOn = !camOn;
            if (kb.f7Key.wasPressedThisFrame) NextMode();
            if (kb.rKey.wasPressedThisFrame && prop != null) Recall(head);
            if (kb.leftBracketKey.isPressed) Zoom(-40f * Time.deltaTime);
            if (kb.rightBracketKey.isPressed) Zoom(40f * Time.deltaTime);
        }

        // cameras

        void MoveCameras(Transform head)
        {
            Target(head, out Vector3 pos, out Quaternion rot);
            float speed;
            if (mode == CamMode.Handheld) speed = playing ? 60f : 20f;
            else speed = new[] { 18f, 9f, 4f }[Mathf.Clamp(smoothing.Value, 0, 2)];
            float t = 1f - Mathf.Exp(-speed * Time.deltaTime);

            var pc = previewCam.transform;
            if (mode == CamMode.Handheld)
            {
                // lerping position made it lag into the body when running, so only smooth rotation
                pc.SetPositionAndRotation(pos, Quaternion.Slerp(pc.rotation, rot, t));
            }
            else pc.SetPositionAndRotation(Vector3.Lerp(pc.position, pos, t), Quaternion.Slerp(pc.rotation, rot, t));
            previewCam.fieldOfView = fov.Value;
            int mask = mode == CamMode.FirstPerson ? Camera.main.cullingMask : seeMeMask;
            previewCam.cullingMask = mask;
            if (monitorCam) monitorCam.cullingMask = mask;

            if (monitorCam != null)
            {
                monitorCam.transform.SetPositionAndRotation(pc.position, pc.rotation);
                monitorCam.fieldOfView = fov.Value;
            }
        }

        void SnapCameras(Transform head)
        {
            if (previewCam == null) return;
            Target(head, out Vector3 pos, out Quaternion rot);
            previewCam.transform.SetPositionAndRotation(pos, rot);
        }

        void Target(Transform head, out Vector3 pos, out Quaternion rot)
        {
            if (mode == CamMode.Handheld)
            {
                var l = selfie ? selfieLens : lens;
                pos = l.position;
                rot = l.rotation;
                return;
            }

            rot = Quaternion.LookRotation(head.forward, Vector3.up); // level horizon
            if (mode == CamMode.FirstPerson) { pos = head.position; return; }

            Vector3 behind = -(rot * Vector3.forward) * thirdPersonDist.Value + Vector3.up * 0.3f;
            pos = KeepOutOfWalls(head.position, head.position + behind);
        }

        Vector3 KeepOutOfWalls(Vector3 from, Vector3 to)
        {
            Vector3 dir = (to - from).normalized;
            float len = Vector3.Distance(from, to);
            Vector3 start = from + dir * 0.35f;
            if (Physics.SphereCast(start, 0.15f, dir, out RaycastHit hit, Mathf.Max(0f, len - 0.35f),
                    Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                return start + dir * Mathf.Max(0f, hit.distance - 0.05f);
            return to;
        }

        void PlaceMenu(Transform head)
        {
            bool show = menuOpen && leftHand != null;
            if (menu.gameObject.activeSelf != show) menu.gameObject.SetActive(show);
            if (!show) return;

            Vector3 pos = leftHand.position + Vector3.up * 0.14f;
            menu.position = pos;
            menu.rotation = Quaternion.LookRotation(pos - head.position, Vector3.up);
        }

        void Refresh()
        {
            SetColor(recLight, Time.time % 1f < 0.55f ? new Color(1f, 0.12f, 0.12f) : new Color(0.25f, 0.03f, 0.03f));

            for (int i = 0; i < tabPages.Length; i++)
                if (tabPages[i].activeSelf != (tab == i)) tabPages[i].SetActive(tab == i);

            bool markers = menuOpen && !playing;
            foreach (var m in spotMarkers) if (m && m.activeSelf != markers) m.SetActive(markers);
            if (spotLine) spotLine.enabled = markers && spotPos.Count > 1;

            if (menuOpen)
            {
                foreach (var t in tiles)
                {
                    if (t.tab != -1 && t.tab != tab) continue;
                    t.value.text = t.text();
                    if (t.bg.color.r < 0.5f) t.bg.color = t.active() ? TileActive : TileIdle;
                }
            }

            if (yHeld > 0.2f) status.text = $"RECALL IN {Mathf.CeilToInt(RecallHold - yHeld)}...";
            else if (stretchHand != null) status.text = $"SIZE {Scale:0.0}x";
            else
            {
                string extra = playing ? "   PLAYING" : follow ? "   FOLLOW" : "";
                status.text = $"{ModeName()}   FOV {Mathf.RoundToInt(fov.Value)}{extra}";
            }
        }

        void ShowEverything(bool on)
        {
            if (prop && prop.activeSelf != on) prop.SetActive(on);
            if (previewCam) previewCam.enabled = on;
            if (!on)
            {
                if (menu) menu.gameObject.SetActive(false);
                if (leftDot) leftDot.SetActive(false);
                if (rightDot) rightDot.SetActive(false);
                foreach (var m in spotMarkers) if (m) m.SetActive(false);
                if (spotLine) spotLine.enabled = false;
            }
            if (cinemachine && cinemachine.enabled == on) cinemachine.enabled = !on;
            if (!on && monitorCam && monitorMaskBefore != 0) monitorCam.cullingMask = monitorMaskBefore;
        }

        // building the prop

        void Build(Transform head)
        {
            prop = new GameObject("ClaudesCam");
            DontDestroyOnLoad(prop);
            var p = prop.transform;

            Box(p, Vector3.zero, new Vector3(W, H, D), Graphite, true);
            Box(p, new Vector3(0f, H / 2f, 0f), new Vector3(W - 0.01f, 0.006f, D + 0.004f), Panel, true);
            Box(p, new Vector3(0f, -H / 2f, 0f), new Vector3(W - 0.01f, 0.006f, D + 0.004f), Panel, true);
            Box(p, new Vector3(-W / 2f, 0f, 0f), new Vector3(0.006f, H - 0.01f, D + 0.004f), Panel, true);
            Box(p, new Vector3(0f, 0f, Front), new Vector3(W - 0.02f, H - 0.02f, 0.004f), Panel, true);
            Box(p, new Vector3(0f, -H / 2f + 0.018f, Front + 0.003f), new Vector3(W - 0.03f, 0.004f, 0.002f), Cyan, false);

            // grip
            Box(p, new Vector3(W / 2f + 0.012f, -0.005f, 0.005f), new Vector3(0.026f, H - 0.03f, D - 0.01f), Rubber, true);
            for (int i = 0; i < 4; i++)
                Box(p, new Vector3(W / 2f + 0.026f, -0.04f + i * 0.024f, 0.005f), new Vector3(0.004f, 0.01f, D - 0.02f), Panel, true);
            Box(p, new Vector3(W / 2f + 0.027f, 0.045f, 0.005f), new Vector3(0.002f, 0.012f, D - 0.03f), Cyan, false);

            // lens
            var lc = new Vector3(-0.015f, -0.002f, Front);
            Disc(p, lc + new Vector3(0f, 0f, 0.018f), 0.090f, 0.036f, Rubber, true);
            Disc(p, lc + new Vector3(0f, 0f, 0.030f), 0.096f, 0.006f, Steel, true);
            Disc(p, lc + new Vector3(0f, 0f, 0.024f), 0.093f, 0.003f, Cyan, false);
            Disc(p, lc + new Vector3(0f, 0f, 0.036f), 0.078f, 0.004f, Graphite, true);
            Disc(p, lc + new Vector3(0f, 0f, 0.0385f), 0.066f, 0.002f, Glass, false);
            Ball(p, lc + new Vector3(0.014f, 0.014f, 0.040f), 0.010f, Color.white);
            lens = Empty(p, "lens", lc + new Vector3(0f, 0f, 0.06f), Quaternion.identity);

            recLight = Ball(p, new Vector3(0.075f, 0.050f, Front + 0.004f), 0.014f, Color.red).GetComponent<Renderer>().material;
            Text(p, new Vector3(0.055f, -0.045f, Front + 0.003f), "CLAUDE'S CAM", 0.0065f, Cyan, true);

            Box(p, new Vector3(0f, H / 2f + 0.006f, 0f), new Vector3(W - 0.02f, 0.008f, D - 0.02f), Rubber, true);

            // back side
            Box(p, ScreenPos + new Vector3(0f, 0f, -0.002f), new Vector3(0.182f, 0.106f, 0.004f), Rubber, true);
            previewRT = new RenderTexture(512, 288, 16);
            var screen = Box(p, ScreenPos + new Vector3(0f, 0f, -0.0045f), new Vector3(ScreenW, ScreenH, 1f), Color.white, false, PrimitiveType.Quad);
            var screenMat = MakeMaterial(Color.white, false, true);
            screenMat.mainTexture = previewRT;
            if (screenMat.HasProperty("_BaseMap")) screenMat.SetTexture("_BaseMap", previewRT);
            screen.GetComponent<Renderer>().material = screenMat;
            Box(p, new Vector3(0f, -0.0545f, Back - 0.003f), new Vector3(ScreenW, 0.002f, 0.002f), Cyan, false);

            var sl = new Vector3(0.088f, -0.060f, Back - 0.002f);
            Disc(p, sl, 0.014f, 0.004f, Steel, true);
            Disc(p, sl + new Vector3(0f, 0f, -0.0025f), 0.009f, 0.002f, Glass, false);
            selfieLens = Empty(p, "selfie lens", new Vector3(0f, -0.004f, Back - 0.04f), Quaternion.Euler(0f, 180f, 0f));

            status = Text(p, new Vector3(0f, -0.0625f, Back - 0.003f), "", 0.010f, Color.white, false);

            var blue = new Color(0.25f, 0.55f, 1f);
            AddTopButton(-0.066f, "FOV-", blue, () => Zoom(-5f));
            AddTopButton(-0.022f, "FOV+", blue, () => Zoom(5f));
            AddTopButton(0.022f, "MODE", new Color(0.25f, 0.95f, 0.45f), NextMode);
            AddTopButton(0.066f, "FLIP", new Color(0.80f, 0.40f, 1f), () => selfie = !selfie);

            prop.transform.localScale = Vector3.one * Mathf.Clamp(size.Value, MinScale, MaxScale);

            BuildMenu();

            rainFx = MakeWeatherFx("ClaudesCam rain", false);
            snowFx = MakeWeatherFx("ClaudesCam snow", true);

            var lineObj = new GameObject("ClaudesCam path");
            DontDestroyOnLoad(lineObj);
            spotLine = lineObj.AddComponent<LineRenderer>();
            spotLine.material = MakeMaterial(Cyan, false, false);
            spotLine.startWidth = spotLine.endWidth = 0.008f;
            spotLine.positionCount = 0;
            spotLine.enabled = false;

            leftFinger = GameFinger("leftHandTriggerCollider");
            rightFinger = GameFinger("rightHandTriggerCollider");
            if (!leftFinger || !rightFinger) Logger.LogWarning("finger pokers not found, falling back to PokeOffset");
            leftDot = Dot();
            rightDot = Dot();

            // reuse the game's shoulder camera, a new camera froze the headset on oculus
            var shoulder = GameObject.Find("Shoulder Camera");
            if (shoulder && monitorOn.Value) monitorCam = shoulder.GetComponent<Camera>();
            if (monitorCam)
            {
                foreach (var b in monitorCam.GetComponents<Behaviour>())
                    if (b && b.GetType().Name == "CinemachineBrain") cinemachine = b;
                monitorCam.nearClipPlane = 0.03f;
                monitorMaskBefore = monitorCam.cullingMask;
                NoXR(monitorCam);
            }
            else Logger.LogWarning("no monitor view (MonitorView off or Shoulder Camera missing)");

            // set everything up before it's active
            var pv = new GameObject("ClaudesCam preview");
            pv.SetActive(false);
            DontDestroyOnLoad(pv);
            previewCam = pv.AddComponent<Camera>();
            previewCam.stereoTargetEye = StereoTargetEyeMask.None;
            previewCam.targetTexture = previewRT;
            previewCam.nearClipPlane = 0.03f;
            previewCam.cullingMask = Camera.main.cullingMask;
            seeMeMask = FaceLayers();
            bool safe = NoXR(previewCam);
            if (!safe) Logger.LogWarning("couldn't turn off XR on the preview camera, back screen disabled");
            pv.SetActive(previewOn.Value && safe);

            RenderPipelineManager.beginCameraRendering += BeforeCameraDraws;
            RenderPipelineManager.endCameraRendering += AfterCameraDraws;
            Camera.onPreCull += BeforeCameraDraws; // non-urp fallback
            Camera.onPostRender += AfterCameraDraws;

            FindDayNight();
            Logger.LogInfo($"ClaudesCam V1 loaded (monitor: {(monitorCam ? monitorCam.name : "none")}, " +
                           $"screen: {(pv.activeSelf ? "on" : "off")}, fingers: {(leftFinger && rightFinger ? "game" : "fallback")})");

            Recall(head);
        }

        void AddTopButton(float x, string label, Color color, Action press)
        {
            float top = H / 2f + 0.010f;
            Box(prop.transform, new Vector3(x, top + 0.002f, 0f), new Vector3(0.031f, 0.006f, 0.036f), Rubber, true);
            var cap = Box(prop.transform, new Vector3(x, top + 0.011f, 0f), new Vector3(0.026f, 0.012f, 0.030f), color, false);
            Text(prop.transform, new Vector3(x, H / 2f - 0.012f, Back - 0.003f), label, 0.0085f, Color.Lerp(color, Color.white, 0.3f), false);
            topButtons.Add(new TopButton { cap = cap.transform, rest = cap.transform.localScale, press = press });
        }

        // wrist menu

        void BuildMenu()
        {
            var go = new GameObject("ClaudesCam menu", typeof(RectTransform));
            DontDestroyOnLoad(go);
            menu = (RectTransform)go.transform;
            menu.localScale = Vector3.one * UiUnit;
            var c = go.AddComponent<Canvas>();
            c.renderMode = RenderMode.WorldSpace;
            c.sortingOrder = 30;
            menu.sizeDelta = MenuSize;

            Img(menu, new Color(0.03f, 0.03f, 0.05f, 0.55f), Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            Img(menu, Cyan, new Vector2(0f, 1f), Vector2.one, new Vector2(0f, -3f), new Vector2(0f, 6f));
            Img(menu, Cyan, Vector2.zero, new Vector2(1f, 0f), new Vector2(0f, 3f), new Vector2(0f, 6f));

            const float gap = 40f, tabH = 200f;
            float tabW = (MenuSize.x - gap * 4f) / 3f;
            float tabY = MenuSize.y / 2f - gap - tabH / 2f;
            string[] names = { "CAMERA", "WORLD", "PLAYERS" };
            for (int i = 0; i < names.Length; i++)
            {
                int which = i;
                float x = -MenuSize.x / 2f + gap + tabW / 2f + i * (tabW + gap);
                AddTile(menu, -1, x, tabY, tabW, tabH, names[i], 110, () => "", () => tab == which, () => tab = which, gap);
            }

            float top = MenuSize.y / 2f - gap * 2f - tabH;

            var camPage = Page();
            tabPages[0] = camPage.gameObject;
            Grid(camPage, 0, top, gap, new[]
            {
                new[]
                {
                    Def("MODE", ModeName, () => mode != CamMode.Handheld || selfie, NextMode),
                    Def("FOLLOW", () => follow ? "ON" : "OFF", () => follow, () => { follow = !follow; followVel = Vector3.zero; }),
                    Def("STICK ZOOM", () => stickZoom.Value ? "ON" : "OFF", () => stickZoom.Value, () => stickZoom.Value = !stickZoom.Value),
                    Def("FACE COSMETICS", () => hideFace.Value ? "DISABLED" : "ON", () => hideFace.Value, () => hideFace.Value = !hideFace.Value),
                },
                new[]
                {
                    Def("ADD SPOT", () => spotPos.Count >= MaxSpots ? "FULL" : $"{spotPos.Count} / {MaxSpots}", () => false, AddSpot),
                    Def("PLAY", () => playing ? "STOP" : spotPos.Count < 2 ? "NEED 2" : "GO", () => playing, PlayOrStop),
                    Def("CLEAR", () => spotPos.Count == 0 ? "-" : "ALL", () => false, ClearSpots),
                    Def("HAPTICS", () => haptics.Value ? "ON" : "OFF", () => haptics.Value, () => haptics.Value = !haptics.Value),
                },
            });

            var worldPage = Page();
            tabPages[1] = worldPage.gameObject;

            var timeRow = new TileDef[TimeNames.Length];
            for (int i = 0; i < TimeNames.Length; i++)
            {
                int pick = i;
                timeRow[i] = Def("TIME", () => TimeNames[pick], () => timeChoice == pick, () => PickTime(pick));
            }

            TileDef WeatherTile(Weather w, string label) => Def("WEATHER", () => label, () => weather == w, () => PickWeather(w));

            Grid(worldPage, 1, top, gap, new[]
            {
                timeRow,
                new[] { WeatherTile(Weather.Game, "GAME"), WeatherTile(Weather.Clear, "CLEAR"), WeatherTile(Weather.Cloudy, "CLOUDY"), WeatherTile(Weather.Fog, "FOG") },
                new[] { WeatherTile(Weather.Rain, "RAIN"), WeatherTile(Weather.Storm, "STORM"), WeatherTile(Weather.Snow, "SNOW") },
            });

            var peoplePage = Page();
            tabPages[2] = peoplePage.gameObject;
            var rows = new TileDef[3][];
            for (int row = 0; row < 3; row++)
            {
                rows[row] = new TileDef[3];
                for (int col = 0; col < 3; col++)
                {
                    int slot = row * 3 + col;
                    rows[row][col] = Def("", () => PersonText(slot), () => IsMuted(slot), () => ToggleMute(slot));
                }
            }
            Grid(peoplePage, 2, top, gap, rows);

            go.SetActive(false);
        }

        struct TileDef { public string title; public Func<string> text; public Func<bool> active; public Action press; }
        static TileDef Def(string title, Func<string> text, Func<bool> active, Action press) =>
            new TileDef { title = title, text = text, active = active, press = press };

        RectTransform Page()
        {
            var page = Rect(menu, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            page.name = "page";
            return page;
        }

        void Grid(RectTransform page, int tabIndex, float top, float gap, TileDef[][] rows)
        {
            float bottom = -MenuSize.y / 2f + gap;
            float rowH = (top - bottom - gap * (rows.Length - 1)) / rows.Length;

            for (int r = 0; r < rows.Length; r++)
            {
                var row = rows[r];
                float w = (MenuSize.x - gap * (row.Length + 1)) / row.Length;
                float y = top - rowH / 2f - r * (rowH + gap);
                for (int c = 0; c < row.Length; c++)
                {
                    float x = -MenuSize.x / 2f + gap + w / 2f + c * (w + gap);
                    var d = row[c];
                    AddTile(page, tabIndex, x, y, w, rowH, d.title, rows.Length > 2 ? 62 : 80, d.text, d.active, d.press, gap);
                }
            }
        }

        void AddTile(RectTransform parent, int tabIndex, float x, float y, float w, float h, string title, int titleSize,
                     Func<string> text, Func<bool> active, Action press, float gap)
        {
            var bg = Img(parent, TileIdle, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(x, y), new Vector2(w, h));
            var box = (RectTransform)bg.transform;

            UText value;
            if (tabIndex == -1)
            {
                UiText(box, title, titleSize, Color.white, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
                value = UiText(box, "", 1, Color.clear, Vector2.zero, Vector2.zero, Vector2.zero, Vector2.zero);
            }
            else
            {
                int fit = Mathf.Min(titleSize, (int)(w * 0.85f / (Mathf.Max(1, title.Length) * 0.62f)));
                UiText(box, title, fit, new Color(0.80f, 0.84f, 0.92f), new Vector2(0f, 0.55f), Vector2.one, Vector2.zero, Vector2.zero);
                value = UiText(box, "", (int)(titleSize * 1.5f), Cyan, Vector2.zero, new Vector2(1f, 0.6f), new Vector2(0f, 0f), new Vector2(-40f, 0f));
                if (title.Length == 0) // player tiles
                {
                    var vr = value.rectTransform;
                    vr.anchorMax = Vector2.one;
                    vr.sizeDelta = new Vector2(-40f, -30f);
                }
                value.horizontalOverflow = HorizontalWrapMode.Wrap;
                value.verticalOverflow = VerticalWrapMode.Truncate;
                value.resizeTextForBestFit = true;
                value.resizeTextMinSize = 20;
                value.resizeTextMaxSize = value.fontSize;
            }

            tiles.Add(new Tile
            {
                tab = tabIndex,
                center = new Vector2(x, y),
                half = new Vector2(w / 2f + gap / 2f, h / 2f + gap / 2f),
                bg = bg, value = value, text = text, active = active, press = press,
            });
        }

        GameObject SpotMarker(Vector3 pos, Quaternion rot, int number)
        {
            var root = new GameObject("ClaudesCam spot " + number);
            DontDestroyOnLoad(root);
            root.transform.SetPositionAndRotation(pos, rot);
            Box(root.transform, Vector3.zero, Vector3.one * 0.035f, Cyan, false).transform.localRotation = Quaternion.Euler(45f, 0f, 45f);
            Box(root.transform, new Vector3(0f, 0f, 0.045f), new Vector3(0.006f, 0.006f, 0.05f), Color.white, false); // facing
            Text(root.transform, new Vector3(0f, 0.045f, 0f), number.ToString(), 0.03f, Cyan, false);
            root.SetActive(menuOpen);
            return root;
        }

        // little helpers

        GameObject Box(Transform parent, Vector3 pos, Vector3 scale, Color color, bool lit, PrimitiveType shape = PrimitiveType.Cube)
        {
            var go = GameObject.CreatePrimitive(shape);
            Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = scale;
            go.GetComponent<Renderer>().material = MakeMaterial(color, lit, false);
            return go;
        }

        GameObject Disc(Transform parent, Vector3 pos, float diameter, float depth, Color color, bool lit)
        {
            // cylinders are 2 units tall
            var go = Box(parent, pos, new Vector3(diameter, depth / 2f, diameter), color, lit, PrimitiveType.Cylinder);
            go.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            return go;
        }

        GameObject Ball(Transform parent, Vector3 pos, float diameter, Color color) =>
            Box(parent, pos, Vector3.one * diameter, color, false, PrimitiveType.Sphere);

        static Transform Empty(Transform parent, string name, Vector3 pos, Quaternion rot)
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent, false);
            t.localPosition = pos;
            t.localRotation = rot;
            return t;
        }

        GameObject Dot()
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Destroy(go.GetComponent<Collider>());
            go.name = "ClaudesCam fingertip";
            go.transform.localScale = Vector3.one * 0.012f;
            go.GetComponent<Renderer>().material = MakeMaterial(Cyan, false, false);
            go.SetActive(false);
            DontDestroyOnLoad(go);
            return go;
        }

        // TextMesh renders through walls, world canvases dont
        static RectTransform WorldCanvas(Transform parent, Vector3 pos, Vector2 uiSize, int order, bool flip = false)
        {
            var go = new GameObject("canvas", typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.localPosition = pos;
            rt.localRotation = flip ? Quaternion.Euler(0f, 180f, 0f) : Quaternion.identity;
            rt.localScale = Vector3.one * UiUnit;
            var c = go.AddComponent<Canvas>();
            c.renderMode = RenderMode.WorldSpace;
            c.sortingOrder = order;
            rt.sizeDelta = uiSize;
            return rt;
        }

        static RectTransform Rect(Transform parent, Vector2 aMin, Vector2 aMax, Vector2 pos, Vector2 sizeDelta)
        {
            var rt = (RectTransform)new GameObject("ui", typeof(RectTransform)).transform;
            rt.SetParent(parent, false);
            rt.anchorMin = aMin;
            rt.anchorMax = aMax;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = pos;
            rt.sizeDelta = sizeDelta;
            return rt;
        }

        static UImage Img(Transform parent, Color c, Vector2 aMin, Vector2 aMax, Vector2 pos, Vector2 sizeDelta)
        {
            var img = Rect(parent, aMin, aMax, pos, sizeDelta).gameObject.AddComponent<UImage>();
            img.color = c;
            img.raycastTarget = false;
            return img;
        }

        static UText UiText(Transform parent, string s, int px, Color c, Vector2 aMin, Vector2 aMax, Vector2 pos, Vector2 sizeDelta)
        {
            var t = Rect(parent, aMin, aMax, pos, sizeDelta).gameObject.AddComponent<UText>();
            t.font = GetFont();
            t.fontSize = px;
            t.fontStyle = FontStyle.Bold;
            t.alignment = TextAnchor.MiddleCenter;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            t.color = c;
            t.text = s;
            return t;
        }

        // height = letter height in meters
        UText Text(Transform parent, Vector3 pos, string s, float height, Color color, bool onFront)
        {
            const int px = 100;
            var canvas = WorldCanvas(parent, pos, new Vector2(px * 12, px * 1.4f), 5, onFront);
            canvas.localScale *= height / (px * UiUnit);
            return UiText(canvas, s, px, color, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        }

        static Font GetFont()
        {
            if (font) return font;
            try { font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); } catch { }
            if (!font) try { font = Resources.GetBuiltinResource<Font>("Arial.ttf"); } catch { }
            return font;
        }

        static Material MakeMaterial(Color color, bool lit, bool textured)
        {
            Shader s = null;
            if (lit) s = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Universal Render Pipeline/Simple Lit");
            if (!s) s = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find(textured ? "Unlit/Texture" : "Unlit/Color") ?? Shader.Find("Standard");

            var m = new Material(s);
            SetColor(m, color);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.55f);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0.3f);
            return m;
        }

        static void SetColor(Material m, Color c)
        {
            if (!m) return;
            m.color = c;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        }

        // turns off urp "allow xr rendering", otherwise the camera can take over the headset
        static bool NoXR(Camera cam)
        {
            Type t = null;
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                if ((t = asm.GetType("UnityEngine.Rendering.Universal.UniversalAdditionalCameraData")) != null) break;
            if (t == null) return true; // not urp

            var data = cam.GetComponent(t) ?? cam.gameObject.AddComponent(t);
            var prop = t.GetProperty("allowXRRendering");
            if (!data || prop == null || !prop.CanWrite) return false;
            prop.SetValue(data, false, null);
            return !(bool)prop.GetValue(data, null);
        }

        // your head is on a layer the headset skips but mirrors draw, so add the mirror layers
        int FaceLayers()
        {
            int mask = Camera.main.cullingMask;
            int mirrorOnly = LayerMask.NameToLayer("MirrorOnly");
            if (mirrorOnly >= 0) mask |= 1 << mirrorOnly;

            foreach (var cam in Resources.FindObjectsOfTypeAll<Camera>())
                if (cam && cam.gameObject.scene.IsValid() && cam.name.ToLower().Contains("mirror"))
                    mask |= cam.cullingMask;

            var extra = new List<string>();
            for (int i = 0; i < 32; i++)
                if ((mask & (1 << i)) != 0 && (Camera.main.cullingMask & (1 << i)) == 0)
                    extra.Add(LayerMask.LayerToName(i));
            Logger.LogInfo("camera also shows layers: " + (extra.Count > 0 ? string.Join(", ", extra) : "none found"));
            return mask;
        }

        // face cosmetics
        // only hidden for our cameras in first person, nobody else sees a difference

        void BeforeCameraDraws(ScriptableRenderContext ctx, Camera cam) => BeforeCameraDraws(cam);
        void AfterCameraDraws(ScriptableRenderContext ctx, Camera cam) => AfterCameraDraws(cam);

        void BeforeCameraDraws(Camera cam)
        {
            if (!hideFace.Value || mode != CamMode.FirstPerson || !camOn) return;
            if (cam == null || (cam != previewCam && cam != monitorCam)) return;

            if (Time.time >= nextFaceScan) ScanFace();
            foreach (var r in faceBits) if (r) r.forceRenderingOff = true;
            faceHidden = true;
        }

        void AfterCameraDraws(Camera cam)
        {
            if (!faceHidden) return;
            foreach (var r in faceBits) if (r) r.forceRenderingOff = false;
            faceHidden = false;
        }

        void ScanFace()
        {
            nextFaceScan = Time.time + 2f;
            faceBits.Clear();

            var rigField = typeof(GorillaTagger).GetField("offlineVRRig", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            var rig = rigField?.GetValue(GorillaTagger.Instance) as Component;
            if (!rig || Camera.main == null) return;

            // closest "head" bone to the headset
            Transform headBone = null;
            float best = float.MaxValue;
            foreach (var t in rig.GetComponentsInChildren<Transform>(true))
            {
                if (!t.name.ToLower().Contains("head")) continue;
                float d = (t.position - Camera.main.transform.position).sqrMagnitude;
                if (d < best) { best = d; headBone = t; }
            }
            if (!headBone) return;

            foreach (var r in headBone.GetComponentsInChildren<Renderer>(true))
                if (!r.name.StartsWith("ClaudesCam")) faceBits.Add(r);
        }

        void OnDestroy()
        {
            RenderPipelineManager.beginCameraRendering -= BeforeCameraDraws;
            RenderPipelineManager.endCameraRendering -= AfterCameraDraws;
            Camera.onPreCull -= BeforeCameraDraws;
            Camera.onPostRender -= AfterCameraDraws;
            AfterCameraDraws(null);
            foreach (var p in people)
                if (muted.Contains(p.key)) foreach (var a in p.voice) if (a) a.mute = false;
            if (timeChoice != 0) PickTime(0);
            if (weather != Weather.Game) PickWeather(Weather.Game);
            if (previewRT) previewRT.Release();
            RestoreFog();
        }
    }
}
