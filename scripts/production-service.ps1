param(
    [Parameter(Mandatory = $true)]
    [ValidateSet("Install", "Update")]
    [string]$Action,

    [string]$InstallDirectory,

    [string]$ServiceName = "FamilyPhotoSync"
)

$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$serverProject = Join-Path $repoRoot "src\FamilyPhotoSync.Server"
$assetsDirectory = Join-Path $repoRoot "assets"
if ([string]::IsNullOrWhiteSpace($InstallDirectory)) {
    $InstallDirectory = Join-Path $assetsDirectory "production"
}
$InstallDirectory = [System.IO.Path]::GetFullPath($InstallDirectory)
$repoPrefix = $repoRoot.TrimEnd("\") + "\"
$assetsPrefix = $assetsDirectory.TrimEnd("\") + "\"
$installPrefix = $InstallDirectory.TrimEnd("\") + "\"
if (($InstallDirectory.StartsWith($repoPrefix, [StringComparison]::OrdinalIgnoreCase) -and
        -not $InstallDirectory.StartsWith($assetsPrefix, [StringComparison]::OrdinalIgnoreCase)) -or
    $InstallDirectory.Equals($repoRoot, [StringComparison]::OrdinalIgnoreCase) -or
    $repoRoot.StartsWith($installPrefix, [StringComparison]::OrdinalIgnoreCase) -or
    $InstallDirectory.Equals($assetsDirectory, [StringComparison]::OrdinalIgnoreCase)) {
    throw "InstallDirectory must not overlap the repository, except for a child of its assets directory."
}

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Run this script from an elevated PowerShell session."
}

$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($Action -eq "Install" -and $null -ne $service) {
    throw "Service '$ServiceName' already exists. Use -Action Update instead."
}
if ($Action -eq "Update" -and $null -eq $service) {
    throw "Service '$ServiceName' is not installed. Use -Action Install first."
}

New-Item -ItemType Directory -Path $assetsDirectory -Force | Out-Null
$publishDirectory = Join-Path $assetsDirectory (".publish-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $publishDirectory | Out-Null
try {
    if ($publishDirectory.Equals($InstallDirectory, [StringComparison]::OrdinalIgnoreCase) -or
        $publishDirectory.StartsWith($installPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "InstallDirectory must not contain the temporary publish directory."
    }

    & dotnet publish $serverProject -c Release -o $publishDirectory
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }

    $developmentLocalData = Join-Path $serverProject "localdata"
    if (Test-Path -LiteralPath $developmentLocalData -PathType Container) {
        Copy-Item -LiteralPath $developmentLocalData -Destination (Join-Path $publishDirectory "localdata") -Recurse -Force
    }

    if (-not (Test-Path -LiteralPath $InstallDirectory)) {
        New-Item -ItemType Directory -Path $InstallDirectory -Force | Out-Null
    }

    $productionSettings = Join-Path $InstallDirectory "appsettings.json"
    if (-not (Test-Path -LiteralPath $productionSettings -PathType Leaf)) {
        Copy-Item -LiteralPath (Join-Path $publishDirectory "appsettings.json") -Destination $productionSettings
    }

    $productionLocalData = Join-Path $InstallDirectory "localdata"
    if (-not (Test-Path -LiteralPath $productionLocalData -PathType Container)) {
        $publishedLocalData = Join-Path $publishDirectory "localdata"
        if (Test-Path -LiteralPath $publishedLocalData -PathType Container) {
            Copy-Item -LiteralPath $publishedLocalData -Destination $productionLocalData -Recurse -Force
        }
    }

    if ($Action -eq "Update" -and $service.Status -ne "Stopped") {
        Stop-Service -Name $ServiceName
        $service = Get-Service -Name $ServiceName
        $service.WaitForStatus([System.ServiceProcess.ServiceControllerStatus]::Stopped, [TimeSpan]::FromSeconds(30))
    }

    & robocopy $publishDirectory $InstallDirectory /MIR /R:2 /W:2 /XF appsettings.json /XD localdata
    if ($LASTEXITCODE -ge 8) {
        throw "Copying the published service failed with robocopy exit code $LASTEXITCODE."
    }

    if ($Action -eq "Install") {
        $executable = Join-Path $InstallDirectory "FamilyPhotoSync.Server.exe"
        if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) {
            throw "Published service executable was not found: $executable"
        }

        New-Service -Name $ServiceName `
            -DisplayName "FamilyPhotoSync" `
            -Description "Family photo/video backup (Android + desktop staging)" `
            -BinaryPathName "`"$executable`"" `
            -StartupType Automatic | Out-Null
    }

    Start-Service -Name $ServiceName
    Write-Host "Service '$ServiceName' deployed to '$InstallDirectory'."
}
catch {
    if ($Action -eq "Update") {
        $service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
        if ($null -ne $service -and $service.Status -eq "Stopped") {
            Start-Service -Name $ServiceName
        }
    }
    throw
}
finally {
    if (Test-Path -LiteralPath $publishDirectory) {
        Remove-Item -LiteralPath $publishDirectory -Recurse -Force
    }
}
