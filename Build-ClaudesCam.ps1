# Builds ClaudesCam V1 and installs it into Gorilla Tag.
# Finds the game automatically if it can; otherwise opens a window so you can pick the folder.
# Your choice is saved in gamepath.txt so you only pick it once.

Add-Type -AssemblyName System.Windows.Forms
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$saveFile = Join-Path $here "gamepath.txt"

function Show-Message($text, $icon = "Information") {
    [System.Windows.Forms.MessageBox]::Show($text, "ClaudesCam setup", "OK", $icon) | Out-Null
}

function Test-GameFolder($path) {
    return $path -and (Test-Path (Join-Path $path "Gorilla Tag_Data\Managed\Assembly-CSharp.dll"))
}

function Find-GameFolder {
    # 1. Saved from last time
    if (Test-Path $saveFile) {
        $saved = (Get-Content $saveFile -Raw).Trim()
        if (Test-GameFolder $saved) { return $saved }
    }
    # 2. Steam libraries
    $libs = @()
    $steam = (Get-ItemProperty "HKCU:\Software\Valve\Steam" -ErrorAction SilentlyContinue).SteamPath
    if ($steam) {
        $libs += $steam
        $vdf = Join-Path $steam "steamapps\libraryfolders.vdf"
        if (Test-Path $vdf) {
            Select-String -Path $vdf -Pattern '"path"\s+"([^"]+)"' | ForEach-Object {
                $libs += $_.Matches[0].Groups[1].Value -replace '\\\\', '\'
            }
        }
    }
    $libs += "C:\Program Files (x86)\Steam"
    foreach ($lib in $libs | Select-Object -Unique) {
        $candidate = Join-Path $lib "steamapps\common\Gorilla Tag"
        if (Test-GameFolder $candidate) { return $candidate }
    }

    # 3. Oculus / Meta app (installs as "another-axiom-gorilla-tag")
    $oculus = @()
    $regLibs = "HKCU:\Software\Oculus VR, LLC\Oculus\Libraries"
    if (Test-Path $regLibs) {
        Get-ChildItem $regLibs -ErrorAction SilentlyContinue | ForEach-Object {
            $orig = (Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue).OriginalPath
            if ($orig) { $oculus += $orig }
        }
    }
    # the usual spots on every drive
    foreach ($drive in (Get-PSDrive -PSProvider FileSystem -ErrorAction SilentlyContinue)) {
        $root = $drive.Root
        $oculus += (Join-Path $root "Program Files\Oculus")
        $oculus += (Join-Path $root "Oculus")
        $oculus += (Join-Path $root "Oculus Apps")
    }
    foreach ($lib in $oculus | Select-Object -Unique) {
        foreach ($sub in @("Software\Software\another-axiom-gorilla-tag", "Software\another-axiom-gorilla-tag")) {
            $candidate = Join-Path $lib $sub
            if (Test-GameFolder $candidate) { return $candidate }
        }
    }
    return $null
}

function Ask-GameFolder {
    $dialog = New-Object System.Windows.Forms.FolderBrowserDialog
    $dialog.Description = "Select your Gorilla Tag folder (the one that contains 'Gorilla Tag.exe')"
    $dialog.ShowNewFolderButton = $false
    while ($true) {
        if ($dialog.ShowDialog() -ne "OK") { return $null }
        if (Test-GameFolder $dialog.SelectedPath) { return $dialog.SelectedPath }
        Show-Message "That doesn't look like the Gorilla Tag folder. Pick the folder that has 'Gorilla Tag.exe' in it." "Warning"
    }
}

# ---- .NET SDK check ----
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Show-Message "The .NET SDK isn't installed. Install it from https://dotnet.microsoft.com/download, then run this again." "Error"
    Start-Process "https://dotnet.microsoft.com/download"
    exit 1
}

# ---- find the game ----
$game = Find-GameFolder
if (-not $game) {
    Show-Message "Couldn't find Gorilla Tag automatically. Click OK, then choose your Gorilla Tag folder."
    $game = Ask-GameFolder
    if (-not $game) { Show-Message "No folder chosen, so nothing was built." "Warning"; exit 1 }
}
Set-Content -Path $saveFile -Value $game

# ---- BepInEx check ----
if (-not (Test-Path (Join-Path $game "BepInEx\core\BepInEx.dll"))) {
    Show-Message "BepInEx isn't installed in:`n$game`n`nInstall BepInEx 5 (for example with MonkeModManager), start the game once, then run this again." "Error"
    exit 1
}

# ---- remove older builds (SmoothCam / DirectorsCam / ClaudesPlan) so two copies don't run at once ----
foreach ($oldName in @("SmoothCam", "DirectorsCam", "ClaudesPlan")) {
    $old = Join-Path $game "BepInEx\plugins\$oldName"
    if (Test-Path $old) {
        Remove-Item $old -Recurse -Force -ErrorAction SilentlyContinue
        if (Test-Path $old) { Show-Message "Couldn't remove the old $oldName folder:`n$old`n`nDelete it yourself so both mods don't load." "Warning" }
        else { Write-Host "Removed old $oldName from plugins" }
    }
}

# ---- carry your old settings over (only the first time) ----
$newCfg = Join-Path $game "BepInEx\config\com.yourname.claudescam.cfg"
foreach ($oldCfgName in @("com.yourname.claudesplan.cfg", "com.yourname.directorscam.cfg", "com.yourname.smoothcam.cfg")) {
    $oldCfg = Join-Path $game "BepInEx\config\$oldCfgName"
    if ((Test-Path $oldCfg) -and -not (Test-Path $newCfg)) {
        Copy-Item $oldCfg $newCfg
        Write-Host "Copied your old settings over"
    }
}

# ---- build ----
Write-Host "Building ClaudesCam V1 for: $game"
Push-Location $here
dotnet build -c Release "-p:GamePath=$game"
$ok = $LASTEXITCODE -eq 0
Pop-Location

if ($ok) {
    # make the zip players download: unzip it into the gorilla tag folder and it lands in the right spot
    $dll = Join-Path $here "bin\Release\netstandard2.1\ClaudesCamV1.dll"
    $out = Join-Path $here "release"
    $stage = Join-Path $out "stage"
    $zip = Join-Path $out "ClaudesCam-V1.zip"
    if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
    $pluginDir = Join-Path $stage "BepInEx\plugins\ClaudesCam"
    New-Item -ItemType Directory -Path $pluginDir -Force | Out-Null
    Copy-Item $dll $pluginDir
    Copy-Item (Join-Path $here "INSTALL.txt") $stage -ErrorAction SilentlyContinue
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path (Join-Path $stage "*") -DestinationPath $zip
    Remove-Item $stage -Recurse -Force

    Show-Message "ClaudesCam V1 is installed!`n`n$game\BepInEx\plugins\ClaudesCam\ClaudesCamV1.dll`n`nThe download zip for players is in:`n$zip"
    Start-Process explorer.exe $out
} else {
    Show-Message "The build failed. Check the black window above for the error message." "Error"
}
