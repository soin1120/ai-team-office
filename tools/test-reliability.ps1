$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root 'obj\ReliabilityTests.exe'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$src = @(Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object FullName) + (Join-Path $root 'obj\Version.cs') + (Join-Path $PSScriptRoot 'ReliabilityTests.cs')
& $csc /nologo /target:exe /main:AITeam.ReliabilityTests /codepage:65001 /utf8output "/out:$out" /reference:System.Web.Extensions.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Management.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll @src
if ($LASTEXITCODE -ne 0) { throw '검증 프로그램 컴파일 실패' }
& $out
if ($LASTEXITCODE -ne 0) { throw '복구·재개 검증 실패' }
