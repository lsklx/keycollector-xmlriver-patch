param(
    [string]$KeyCollectorPath,
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
if (-not $KeyCollectorPath) {
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Key Collector 4'),
        (Join-Path $env:ProgramFiles 'Key Collector 4')
    )
    $KeyCollectorPath = $candidates | Where-Object {
        Test-Path -LiteralPath (Join-Path $_ 'KeyCollector.exe')
    } | Select-Object -First 1
}
if (-not $KeyCollectorPath) {
    throw 'Set -KeyCollectorPath to the directory containing KeyCollector.exe.'
}
$program = (Resolve-Path -LiteralPath $KeyCollectorPath).Path
$version = (Get-Item -LiteralPath (Join-Path $program 'KeyCollector.exe')).VersionInfo.ProductVersion
if ($version -ne '4.2.8295.18319') {
    throw "Unsupported Key Collector version: $version. Expected 4.2.8295.18319."
}

$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$source = Join-Path $PSScriptRoot 'source'
$out = Join-Path $PSScriptRoot 'build'
[IO.Directory]::CreateDirectory($out) | Out-Null
$programReferences = @(
    'KeyCollector.ModuleBase', 'Castle.Core', 'KeyCollector.ModuleBase.Parsing', 'Ninject', 'Prism',
    'InfragisticsWPF4.Ribbon.v21.2', 'InfragisticsWPF4.DockManager.v21.2', 'InfragisticsWPF4.DataPresenter.v21.2',
    'InfragisticsWPF4.v21.2', 'Prism.Wpf', 'KeyCollector.Core', 'KeyCollector.SQL'
) | ForEach-Object { Join-Path $program ('Common\' + $_ + '.dll') }
$frameworkReferences = @(
    'System.Web.Extensions.dll', 'System.Web.dll', 'System.Data.dll', 'System.Core.dll', 'System.Xaml.dll', 'System.Xml.Linq.dll',
    'WPF\PresentationCore.dll', 'WPF\PresentationFramework.dll', 'WPF\WindowsBase.dll'
) | ForEach-Object { Join-Path $framework $_ }
$moduleReferences = @('Module.XMLRiver.dll', 'Module.YandexBase.Shared.dll', 'Module.SERP.Shared.dll') |
    ForEach-Object { Join-Path $program ('Modules\' + $_) }
$references = $programReferences + $frameworkReferences + $moduleReferences
foreach ($file in @($compiler) + $references) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
        throw "Missing build dependency: $file"
    }
}
$referenceArguments = $references | ForEach-Object { '/r:' + $_ }
$files = Get-ChildItem -LiteralPath $source -Recurse -Filter '*.cs' | Select-Object -ExpandProperty FullName
$module = Join-Path $out 'Module.XMLRiverNew.dll'
$resource = (Join-Path $source 'XMLRiverNew.frequency.png') + ',XMLRiverNew.frequency.png'
& $compiler /nologo /target:library /langversion:5 /optimize+ ('/out:' + $module) ('/resource:' + $resource) @referenceArguments @files
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if ($Verify) {
    $verifier = Join-Path $out 'Verify.exe'
    & $compiler /nologo /target:exe /langversion:5 /optimize+ ('/out:' + $verifier) ('/resource:' + $resource) @referenceArguments @files (Join-Path $PSScriptRoot 'Verify.cs')
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & $verifier $program $out
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
Get-FileHash -LiteralPath $module -Algorithm SHA256
