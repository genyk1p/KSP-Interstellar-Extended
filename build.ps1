# Builds the whole solution (Interstellar.dll, InterstellarFuelSwitch.dll, Interstellar_Redist.dll, PhotonSail.dll)
# with the .NET SDK's MSBuild, without Visual Studio or the .NET Framework developer packs.
#
#   powershell -ExecutionPolicy Bypass -File build.ps1            # build
#   powershell -ExecutionPolicy Bypass -File build.ps1 -Deploy    # build and copy the DLLs into the game (KSP must be closed)
#   powershell -ExecutionPolicy Bypass -File build.ps1 -Deploy -NoBuild   # copy the last build only (MCP restart_game)
#
# Needs: .NET SDK (dotnet), and the KSP install referenced by the HintPaths in the .csproj files.
# Reference assemblies for .NET Framework 4.7.2 and 4.8 come from the NuGet cache; if they are missing,
# any SDK-style project targeting net472/net48 restores them (or run: dotnet new classlib -f net48; dotnet restore).
param(
    [switch]$Deploy,
    [switch]$NoBuild,
    [string]$Ksp = 'C:\Program Files (x86)\Steam\steamapps\common\Kerbal Space Program',
    [string]$Backup = 'C:\Games\ClaudeKSP\save_backups\WarpPlugin_1.29.6_ckan'
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

# One folder holding both framework versions: FNPlugin targets 4.8 (Waterfall.dll is built for 4.8), the rest 4.7.2.
$nuget = Join-Path $env:USERPROFILE '.nuget\packages'
$refRoot = Join-Path $root '.refasm'
$refFw = Join-Path $refRoot '.NETFramework'
New-Item -ItemType Directory -Force $refFw | Out-Null
foreach ($v in @('472', '48')) {
    $src = Get-ChildItem (Join-Path $nuget "microsoft.netframework.referenceassemblies.net$v") -Directory -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending | Select-Object -First 1
    if (-not $src) { throw "reference assemblies for net$v not found in $nuget" }
    $fwDir = Get-ChildItem (Join-Path $src.FullName 'build\.NETFramework') -Directory | Select-Object -First 1
    $link = Join-Path $refFw $fwDir.Name
    if (-not (Test-Path $link)) { cmd /c mklink /J "$link" "$($fwDir.FullName)" | Out-Null }
}

if (-not $NoBuild) {
    # PathMap keeps the local folder out of the DLLs (the PDB path in their debug headers)
    dotnet msbuild (Join-Path $root 'WarpPlugin.sln') -p:Configuration=Release "-p:TargetFrameworkRootPath=$refRoot" "-p:PathMap=$root=/_/KSPIE" -v:m -nologo
    if ($LASTEXITCODE -ne 0) { throw 'build failed' }
}
foreach ($dll in 'FNPlugin\bin\Release\Interstellar.dll', 'Redist\bin\Release\Interstellar_Redist.dll',
                 'FuelSwitch\bin\Release\InterstellarFuelSwitch.dll') {
    if (-not (Test-Path (Join-Path $root $dll))) { throw "not built: $dll" }
}

if ($Deploy) {
    if (Get-Process KSP_x64 -ErrorAction SilentlyContinue) { throw 'KSP is running: the DLLs are locked' }
    $gd = Join-Path $Ksp 'GameData'
    $gameWarp = Join-Path $gd 'WarpPlugin'

    # InterstellarFuelSwitch.dll is deployed too (below), built from the fork's 3.30.0 source: refuse before copying
    # anything when the installed IFS is missing or another version (a CKAN upgrade — merge upstream first, FORK.md).
    $ifsPlugins = Join-Path $gd 'InterstellarFuelSwitch\Plugins'
    $ifsVersionFile = Join-Path $ifsPlugins 'InterstellarFuelSwitch.version'
    if (-not (Test-Path $ifsVersionFile)) { throw "InterstellarFuelSwitch is not installed: $ifsVersionFile" }
    $ifsV = (Get-Content $ifsVersionFile -Raw | ConvertFrom-Json).VERSION
    $ifsVersion = "$($ifsV.MAJOR).$($ifsV.MINOR).$($ifsV.PATCH)"
    if ($ifsVersion -ne '3.30.0') {
        throw "installed InterstellarFuelSwitch is $ifsVersion, the fork's FuelSwitch source is 3.30.0: merge upstream before deploying (FORK.md)"
    }

    # First deploy: keep the CKAN-installed WarpPlugin (release 1.29.6) to roll back to.
    $backup = $Backup
    if ((Test-Path $gameWarp) -and -not (Test-Path $backup)) {
        robocopy $gameWarp $backup /E /NFL /NDL /NJH /NJS /NP | Out-Null
        Write-Host "backup of the installed WarpPlugin: $backup"
    }

    # Configs, models, localization: copy what changed, never delete (the game keeps its own @thumbs there).
    robocopy (Join-Path $root 'GameData\WarpPlugin') $gameWarp /E /NFL /NDL /NJH /NJS /NP /XD '@thumbs' | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed with code $LASTEXITCODE" }

    # The committed GameData DLL is the old upstream binary: put the fresh build over it.
    Copy-Item (Join-Path $root 'FNPlugin\bin\Release\Interstellar.dll') (Join-Path $gameWarp 'Plugins\') -Force
    Copy-Item (Join-Path $root 'FNPlugin\bin\Release\Interstellar.pdb') (Join-Path $gameWarp 'Plugins\') -Force
    # Interstellar.dll needs the Interstellar_Redist.dll built with it (fields added after 1.29.6, e.g.
    # ResourceBuffers.MaxProcessingDeltaTime): an old one fails part compilation with MissingFieldException.
    if (Test-Path (Join-Path $gd 'Interstellar_Redist.dll')) {
        $redistBackup = Join-Path $backup '..\Interstellar_Redist.dll.1.29.6'
        if (-not (Test-Path $redistBackup)) { Copy-Item (Join-Path $gd 'Interstellar_Redist.dll') $redistBackup }
    }
    Copy-Item (Join-Path $root 'Redist\bin\Release\Interstellar_Redist.dll') $gd -Force

    # InterstellarFuelSwitch: only its DLL comes from the fork (the background resource converter); its configs, models
    # and localization stay the CKAN-installed ones (3.30.0, the version the fork's source is). The CKAN-installed DLL
    # (byte-identical to upstream's committed 3.30.0 binary) is kept once in save_backups to roll back to; the .pdb is
    # overwritten without a backup. The version check is at the top of this block.
    $ifsBackup = Join-Path $backup '..\InterstellarFuelSwitch.dll.3.30.0'
    if ((Test-Path (Join-Path $ifsPlugins 'InterstellarFuelSwitch.dll')) -and -not (Test-Path $ifsBackup)) {
        Copy-Item (Join-Path $ifsPlugins 'InterstellarFuelSwitch.dll') $ifsBackup
    }
    Copy-Item (Join-Path $root 'FuelSwitch\bin\Release\InterstellarFuelSwitch.dll') $ifsPlugins -Force
    Copy-Item (Join-Path $root 'FuelSwitch\bin\Release\InterstellarFuelSwitch.pdb') $ifsPlugins -Force

    # Module Manager must re-run the patches.
    Remove-Item (Join-Path $gd 'ModuleManager.ConfigCache'), (Join-Path $gd 'ModuleManager.ConfigSHA'), (Join-Path $gd 'ModuleManager.Physics'), (Join-Path $gd 'ModuleManager.TechTree') -ErrorAction SilentlyContinue
    Write-Host "deployed to $gameWarp"
}
