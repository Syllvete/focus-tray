param(
    [switch]$CoreOnly,
    [switch]$Test,
    [ValidateSet('x64', 'AnyCPU')]
    [string]$Platform = 'x64',
    [string]$CscPath
)

$ErrorActionPreference = 'Stop'

$RootDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$SrcDir = Join-Path $RootDir 'src'
$BinDir = Join-Path $RootDir 'bin'
$Manifest = Join-Path $RootDir 'app.manifest'

function Find-RoslynCsc {
    param([string]$Override)
    if ($Override) {
        if (-not (Test-Path -LiteralPath $Override)) {
            throw "Specified csc.exe not found at $Override"
        }
        return $Override
    }

    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $found = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\Roslyn\csc.exe' 2>$null | Select-Object -First 1
        if ($found -and (Test-Path -LiteralPath $found)) {
            return $found
        }
    }

    $cscOnPath = Get-Command 'csc.exe' -ErrorAction SilentlyContinue
    if ($cscOnPath -and $cscOnPath.Source -notlike '*\Microsoft.NET\Framework*') {
        return $cscOnPath.Source
    }

    throw "Roslyn csc.exe not found. Install Visual Studio / Build Tools (MSBuild component) or pass -CscPath."
}

$RoslynCsc = Find-RoslynCsc -Override $CscPath

$FxDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path -LiteralPath $FxDir)) {
    throw ".NET Framework 4.8 reference assemblies not found at $FxDir"
}
$WpfDir = Join-Path $FxDir 'WPF'

if (-not (Test-Path -LiteralPath $BinDir)) {
    New-Item -ItemType Directory -Force -Path $BinDir | Out-Null
}

$sources = @(
    Get-ChildItem -LiteralPath $SrcDir -Recurse -Filter '*.cs' |
        Sort-Object FullName |
        ForEach-Object { $_.FullName }
)

if ($CoreOnly -or $Test) {
    $sources = @($sources | Where-Object { $_ -like '*\Contracts\*' -or $_ -like '*\Core\*' })
    $outFile = Join-Path $BinDir 'FocusTray.Core.dll'
    $targetType = 'library'
} else {
    $outFile = Join-Path $BinDir 'FocusTray.exe'
    $targetType = 'winexe'
}

if ($sources.Count -eq 0) {
    throw "No C# source files found under $SrcDir"
}

$refs = @(
    (Join-Path $FxDir 'mscorlib.dll'),
    (Join-Path $FxDir 'System.dll'),
    (Join-Path $FxDir 'System.Core.dll'),
    (Join-Path $FxDir 'System.Xml.dll'),
    (Join-Path $FxDir 'System.Runtime.Serialization.dll'),
    (Join-Path $FxDir 'System.Web.Extensions.dll'),
    (Join-Path $FxDir 'System.Drawing.dll'),
    (Join-Path $FxDir 'System.Xaml.dll'),
    (Join-Path $WpfDir 'WindowsBase.dll'),
    (Join-Path $WpfDir 'PresentationCore.dll'),
    (Join-Path $WpfDir 'PresentationFramework.dll')
)

$cscArgs = New-Object System.Collections.Generic.List[string]
$cscArgs.Add('/nologo')
$cscArgs.Add('/noconfig')
$cscArgs.Add('/nostdlib+')
$cscArgs.Add('/langversion:latest')
$cscArgs.Add("/platform:$Platform")
$cscArgs.Add("/target:$targetType")
$cscArgs.Add('/optimize+')
$cscArgs.Add('/deterministic')
$cscArgs.Add('/utf8output')
if (-not $CoreOnly -and -not $Test) {
    $cscArgs.Add("/win32manifest:$Manifest")
}
$cscArgs.Add("/out:$outFile")
foreach ($r in $refs) {
    $cscArgs.Add("/reference:$r")
}
foreach ($s in $sources) {
    $cscArgs.Add($s)
}

& $RoslynCsc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "csc.exe failed with exit code $LASTEXITCODE"
}

Write-Output "Built: $outFile ($($sources.Count) source files, platform=$Platform, csc=$RoslynCsc)"

if ($Test) {
    $testDir = Join-Path ([System.IO.Path]::GetTempPath()) ("focustray-test-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $testDir | Out-Null
    try {
        Copy-Item -LiteralPath $outFile -Destination (Join-Path $testDir 'FocusTray.Core.dll') -Force
        $workerSrc = Join-Path $RootDir 'tests\TestWorker.cs'
        $verifySrc = Join-Path $RootDir 'tests\CoreVerify.cs'
        $workerA = Join-Path $testDir 'WorkerA.exe'
        $workerB = Join-Path $testDir 'WorkerB.exe'
        $verifyExe = Join-Path $testDir 'CoreVerify.exe'

        & $RoslynCsc /nologo /platform:$Platform /target:exe "/out:$workerA" $workerSrc
        if ($LASTEXITCODE -ne 0) { throw "TestWorker build failed" }
        Copy-Item -LiteralPath $workerA -Destination $workerB -Force

        & $RoslynCsc /nologo /noconfig /nostdlib+ /langversion:latest /platform:$Platform /target:exe `
            "/reference:$(Join-Path $FxDir 'mscorlib.dll')" `
            "/reference:$(Join-Path $FxDir 'System.dll')" `
            "/reference:$(Join-Path $FxDir 'System.Core.dll')" `
            "/reference:$(Join-Path $FxDir 'System.Windows.Forms.dll')" `
            "/reference:$(Join-Path $FxDir 'System.Runtime.Serialization.dll')" `
            "/reference:$(Join-Path $testDir 'FocusTray.Core.dll')" `
            "/out:$verifyExe" $verifySrc
        if ($LASTEXITCODE -ne 0) { throw "CoreVerify build failed" }

        & $verifyExe $workerA $workerB
        if ($LASTEXITCODE -ne 0) { throw "CoreVerify failed with exit code $LASTEXITCODE" }
    } finally {
        Remove-Item -LiteralPath $testDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
