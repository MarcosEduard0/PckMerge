param([ValidateSet('Debug','Release')][string]$Configuration = 'Release', [switch]$SkipNative, [switch]$Test)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
Push-Location $projectRoot
try {
    $source = Get-Content -LiteralPath native/source.json -Raw | ConvertFrom-Json
    if (!(Test-Path -LiteralPath external/WinPCK/PckDll/WinPCK_dll.vcxproj)) {
        & git submodule update --init external/WinPCK
        if ($LASTEXITCODE) { throw 'Não foi possível obter o motor nativo.' }
    }
    $revision = & git -C external/WinPCK rev-parse HEAD
    if ($revision -ne $source.commit) { throw 'O submódulo não corresponde à revisão fixada em native/source.json.' }
    if (!$SkipNative) {
        $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
        $msbuild = & $vswhere -latest -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -find 'MSBuild/**/Bin/MSBuild.exe' | Select-Object -First 1
        if (!$msbuild) { throw 'Instale o workload Desenvolvimento para desktop com C++ no Visual Studio.' }
        $nativeRoot = ((Resolve-Path external/WinPCK).Path.Replace('\','/')) + '/'
        & $msbuild external/WinPCK/PckDll/WinPCK_dll.vcxproj /m:1 /nr:false /p:Configuration=Release /p:Platform=x64 "/p:SolutionDir=$nativeRoot" /verbosity:quiet /nologo
        if ($LASTEXITCODE) { throw 'Falha ao compilar o motor nativo.' }
        Copy-Item -LiteralPath external/WinPCK/Release/pckdll_x64.dll -Destination native/pckdll_x64.dll -Force
        @{ repository=$source.repository; commit=$revision; sha256=(Get-FileHash native/pckdll_x64.dll -Algorithm SHA256).Hash } |
            ConvertTo-Json | Set-Content -LiteralPath native/provenance.json -Encoding UTF8
    }
    if (!(Test-Path native/provenance.json)) { throw 'Compile o motor nativo antes de usar -SkipNative.' }
    & dotnet build PckMerge.sln -c $Configuration -p:UseSharedCompilation=false -m:1 /nr:false --nologo --verbosity minimal
    if ($LASTEXITCODE) { throw 'Falha ao compilar a solução .NET.' }
    if ($Test) {
        & dotnet run --project tests/PckMerge.Tests -c $Configuration --no-build
        if ($LASTEXITCODE) { throw 'Os testes de regressão falharam.' }
    }
    $destination = Join-Path $projectRoot "artifacts/app/$Configuration"
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    foreach ($obsolete in @('PckMerge.Worker.exe','PckMerge.Worker.deps.json','PckMerge.Worker.runtimeconfig.json','pckdll_x64.dll','provenance.json')) {
        $obsoletePath = Join-Path $destination $obsolete
        if (Test-Path -LiteralPath $obsoletePath -PathType Leaf) { Remove-Item -LiteralPath $obsoletePath }
    }
    $appOutput = Join-Path $projectRoot "src/PckMerge.App/bin/$Configuration/net10.0-windows"
    Get-ChildItem -LiteralPath $appOutput -File | Where-Object { $_.Name -notmatch '^PckMerge\.Worker\.' -and $_.Name -notin @('pckdll_x64.dll','provenance.json') } |
        Copy-Item -Destination $destination -Force
    Copy-Item (Join-Path $appOutput 'worker') -Destination $destination -Recurse -Force
    Copy-Item README.md,THIRD-PARTY-NOTICES.md -Destination $destination -Force
    Write-Host "Aplicação pronta: $destination/PckMerge.exe"
}
finally { Pop-Location }
