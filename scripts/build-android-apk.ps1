#Requires -Version 5.1
<#
.SYNOPSIS
    Builds the FamilyPhotoSync Android client APK.

.DESCRIPTION
    Wraps the Gradle wrapper so a build is reproducible from any PowerShell session: it locates a
    JDK 17+, validates the Android SDK path configured in android\local.properties (or ANDROID_HOME),
    runs the requested Gradle tasks, copies the resulting APK to assets\android and optionally
    installs it on a connected device.

.PARAMETER Configuration
    Debug (default) or Release. Release builds are unsigned unless a signingConfig is added to
    android\app\build.gradle.kts.

.PARAMETER Test
    Also run the JVM unit tests (:app:test<Configuration>UnitTest).

.PARAMETER Lint
    Also run Android lint (:app:lint<Configuration>).

.PARAMETER Install
    Install the APK with adb (uses -DeviceSerial when several devices are connected).

.PARAMETER DeviceSerial
    adb serial to target, e.g. from `adb devices`.

.PARAMETER JavaHome
    JDK 17+ to use. Defaults to JAVA_HOME, then the usual JDK/Android Studio install locations.

.PARAMETER OutputDirectory
    Where the APK is copied. Defaults to assets\android (git-ignored).

.EXAMPLE
    .\scripts\build-android-apk.ps1

.EXAMPLE
    .\scripts\build-android-apk.ps1 -Configuration Release -Test -Lint

.EXAMPLE
    .\scripts\build-android-apk.ps1 -Install -DeviceSerial R58M12345AB
#>
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Debug",

    [switch]$Test,

    [switch]$Lint,

    [switch]$Install,

    [string]$DeviceSerial,

    [string]$JavaHome,

    [string]$OutputDirectory
)

$ErrorActionPreference = "Stop"

$isWindowsHost = $env:OS -eq "Windows_NT"
$executableSuffix = if ($isWindowsHost) { ".exe" } else { "" }

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$androidDirectory = Join-Path $repoRoot "android"
$gradleScript = if ($isWindowsHost) { Join-Path $androidDirectory "gradlew.bat" } else { Join-Path $androidDirectory "gradlew" }
if (-not (Test-Path -LiteralPath $gradleScript -PathType Leaf)) {
    throw "Gradle wrapper not found in '$androidDirectory'."
}

function ConvertTo-JavaMajor {
    param([string]$Version)

    $clean = $Version -replace "^[^0-9]*", ""
    if ($clean -match "^1\.(\d+)") { return [int]$Matches[1] }
    if ($clean -match "^(\d+)") { return [int]$Matches[1] }
    return 0
}

function Get-JavaMajor {
    param([string]$Path)

    $releaseFile = Join-Path $Path "release"
    if (Test-Path -LiteralPath $releaseFile -PathType Leaf) {
        $match = Select-String -LiteralPath $releaseFile -Pattern '^JAVA_VERSION="?([^"\r\n]+)' | Select-Object -First 1
        if ($null -ne $match) {
            return ConvertTo-JavaMajor $match.Matches[0].Groups[1].Value
        }
    }

    return ConvertTo-JavaMajor (Split-Path -Leaf $Path)
}

function Find-JavaHome {
    param([string]$Explicit)

    if (-not [string]::IsNullOrWhiteSpace($Explicit)) {
        $explicitCandidate = $Explicit.TrimEnd("\", "/")
        if (-not (Test-Path -LiteralPath (Join-Path $explicitCandidate ("bin" + [System.IO.Path]::DirectorySeparatorChar + "java" + $executableSuffix)) -PathType Leaf)) {
            throw "JavaHome '$Explicit' does not contain bin\java$executableSuffix."
        }
        $explicitMajor = Get-JavaMajor $explicitCandidate
        if ($explicitMajor -lt 17) {
            throw "JavaHome '$Explicit' is Java $explicitMajor; FamilyPhotoSync needs JDK 17 or newer."
        }
        return @{ Path = $explicitCandidate; Major = $explicitMajor }
    }

    $candidates = New-Object System.Collections.Generic.List[string]
    if (-not [string]::IsNullOrWhiteSpace($env:JAVA_HOME)) {
        $candidates.Add($env:JAVA_HOME.TrimEnd("\", "/"))
    }

    $searchRoots = New-Object System.Collections.Generic.List[string]
    if ($isWindowsHost) {
        $bases = @($env:ProgramFiles, ${env:ProgramFiles(x86)}, $env:LOCALAPPDATA)
        foreach ($base in $bases) {
            if ([string]::IsNullOrWhiteSpace($base)) {
                continue
            }
            foreach ($vendor in @("Eclipse Adoptium", "Java", "Microsoft", "Amazon Corretto", "Zulu")) {
                $searchRoots.Add((Join-Path $base $vendor))
            }
            $searchRoots.Add((Join-Path $base "Android\Android Studio"))
            $searchRoots.Add((Join-Path $base "Programs\Android Studio"))
        }
    }
    else {
        foreach ($root in @("/usr/lib/jvm", "/opt/java", "/opt/jdk")) {
            $searchRoots.Add($root)
        }
    }
    if (-not [string]::IsNullOrWhiteSpace($env:USERPROFILE)) {
        $searchRoots.Add((Join-Path $env:USERPROFILE ".jdks"))
    }
    if (-not [string]::IsNullOrWhiteSpace($env:HOME)) {
        $searchRoots.Add((Join-Path $env:HOME ".jdks"))
    }

    foreach ($root in ($searchRoots | Select-Object -Unique)) {
        if (-not (Test-Path -LiteralPath $root -PathType Container)) {
            continue
        }

        $studioRuntime = Join-Path $root "jbr"
        if (Test-Path -LiteralPath $studioRuntime -PathType Container) {
            $candidates.Add($studioRuntime)
        }

        Get-ChildItem -LiteralPath $root -Directory -ErrorAction SilentlyContinue |
            ForEach-Object { $candidates.Add($_.FullName) }
    }

    $best = $null
    foreach ($candidate in ($candidates | Select-Object -Unique)) {
        if (-not (Test-Path -LiteralPath (Join-Path $candidate ("bin" + [System.IO.Path]::DirectorySeparatorChar + "java" + $executableSuffix)) -PathType Leaf)) {
            continue
        }

        $major = Get-JavaMajor $candidate
        if ($major -ge 17 -and ($null -eq $best -or $major -gt $best.Major)) {
            $best = @{ Path = $candidate; Major = $major }
        }
    }

    return $best
}

$java = Find-JavaHome -Explicit $JavaHome
if ($null -eq $java) {
    throw "No JDK 17+ found. Install one (e.g. Temurin or Android Studio) and pass -JavaHome or set JAVA_HOME."
}

$localProperties = Join-Path $androidDirectory "local.properties"
$sdkDirectory = $null
if (Test-Path -LiteralPath $localProperties -PathType Leaf) {
    $sdkLine = Select-String -LiteralPath $localProperties -Pattern '^\s*sdk\.dir\s*=\s*(.+?)\s*$' | Select-Object -First 1
    if ($null -ne $sdkLine) {
        $sdkDirectory = $sdkLine.Matches[0].Groups[1].Value -replace "\\\\", "\" -replace "\\:", ":"
    }
}
if ([string]::IsNullOrWhiteSpace($sdkDirectory) -and -not [string]::IsNullOrWhiteSpace($env:ANDROID_HOME)) {
    $sdkDirectory = $env:ANDROID_HOME
}
if ([string]::IsNullOrWhiteSpace($sdkDirectory)) {
    throw "Android SDK not configured. Create android\local.properties with 'sdk.dir=<path to android-sdk>' (see doc\android-client.md) or set ANDROID_HOME."
}
if (-not (Test-Path -LiteralPath $sdkDirectory -PathType Container)) {
    throw "Android SDK directory '$sdkDirectory' does not exist."
}

$tasks = @(":app:assemble$Configuration")
if ($Test) { $tasks += ":app:test$($Configuration)UnitTest" }
if ($Lint) { $tasks += ":app:lint$Configuration" }

Write-Host "JDK:          $($java.Path) (major $($java.Major))"
Write-Host "Android SDK:  $sdkDirectory"
Write-Host "Gradle tasks: $($tasks -join ' ')"
Write-Host ""

$env:JAVA_HOME = $java.Path
Push-Location -LiteralPath $androidDirectory
try {
    & $gradleScript @tasks
    if ($LASTEXITCODE -ne 0) {
        throw "Gradle failed with exit code $LASTEXITCODE."
    }
}
finally {
    Pop-Location
}

$apkDirectory = Join-Path $androidDirectory ("app" + [System.IO.Path]::DirectorySeparatorChar + "build" + [System.IO.Path]::DirectorySeparatorChar + "outputs" + [System.IO.Path]::DirectorySeparatorChar + "apk" + [System.IO.Path]::DirectorySeparatorChar + $Configuration.ToLowerInvariant())
if (-not (Test-Path -LiteralPath $apkDirectory -PathType Container)) {
    throw "Expected the APK in '$apkDirectory', but the folder does not exist."
}

$apk = Get-ChildItem -LiteralPath $apkDirectory -Filter "*.apk" -File |
    Sort-Object @{ Expression = { $_.Name -like "*unsigned*" } }, @{ Expression = { $_.LastWriteTime }; Descending = $true } |
    Select-Object -First 1
if ($null -eq $apk) {
    throw "No APK was produced in '$apkDirectory'."
}

$buildFile = Join-Path $androidDirectory ("app" + [System.IO.Path]::DirectorySeparatorChar + "build.gradle.kts")
$versionName = "0.0.0"
if (Test-Path -LiteralPath $buildFile -PathType Leaf) {
    $versionMatch = Select-String -LiteralPath $buildFile -Pattern 'versionName\s*=\s*"([^"]+)"' | Select-Object -First 1
    if ($null -ne $versionMatch) {
        $versionName = $versionMatch.Matches[0].Groups[1].Value
    }
}

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $repoRoot ("assets" + [System.IO.Path]::DirectorySeparatorChar + "android")
}
$OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)
if (-not (Test-Path -LiteralPath $OutputDirectory -PathType Container)) {
    New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
}

$target = Join-Path $OutputDirectory ("FamilyPhotoSync-" + $versionName + "-" + $Configuration.ToLowerInvariant() + ".apk")
Copy-Item -LiteralPath $apk.FullName -Destination $target -Force

$hasSigningConfig = $false
if (Test-Path -LiteralPath $buildFile -PathType Leaf) {
    $hasSigningConfig = [bool](Select-String -LiteralPath $buildFile -Pattern "signingConfig\s*=" -Quiet)
}
if ($Configuration -eq "Release" -and ($apk.Name -like "*unsigned*" -or -not $hasSigningConfig)) {
    Write-Warning "The release APK is unsigned (no signingConfig in android\app\build.gradle.kts). Configure a signing key before distributing it."
}

$sizeMb = [math]::Round((Get-Item -LiteralPath $target).Length / 1MB, 1)
Write-Host ""
Write-Host "APK: $target ($sizeMb MB)"

if ($Install) {
    $adb = $null
    $platformTools = Join-Path $sdkDirectory ("platform-tools")
    $adbCandidate = Join-Path $platformTools ("adb" + $executableSuffix)
    if (Test-Path -LiteralPath $adbCandidate -PathType Leaf) {
        $adb = $adbCandidate
    }
    else {
        $adbCommand = Get-Command "adb" -ErrorAction SilentlyContinue
        if ($null -ne $adbCommand) {
            $adb = $adbCommand.Source
        }
    }
    if ($null -eq $adb) {
        throw "adb not found in '$platformTools' or on PATH. Install Android platform-tools or skip -Install."
    }

    $adbArguments = @()
    if (-not [string]::IsNullOrWhiteSpace($DeviceSerial)) {
        $adbArguments += @("-s", $DeviceSerial)
    }
    $adbArguments += @("install", "-r", $target)

    & $adb @adbArguments
    if ($LASTEXITCODE -ne 0) {
        throw "adb install failed with exit code $LASTEXITCODE."
    }

    Write-Host "Installed on device."
}
