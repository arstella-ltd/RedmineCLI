# Blood の道具一式を環境へ通し、blood のサブコマンドを実行する。
#   scripts/build.ps1                  redmine.exe をリリースビルドする
#   scripts/build.ps1 test             テストを実行する
#   scripts/build.ps1 check            型検査だけを行う
# $env:BLOOD_HOME に dist/ と llvm/ を含むフォルダーを指定する。
param(
    [ValidateSet('build', 'test', 'check', 'lock', 'fetch', 'lint')] [string] $Command = 'build',
    [string] $BloodHome = $env:BLOOD_HOME,
    [switch] $Clean
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
if (-not $BloodHome) { throw 'Set BLOOD_HOME (or pass -BloodHome) to the folder that contains dist\bin\blood.exe and llvm\bin.' }
$blood = Join-Path $BloodHome 'dist\bin\blood.exe'

# リンクに要る MSVC と Windows SDK の LIB と INCLUDE だけを取り込む。
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
cmd /c "`"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul 2>&1 && set" | ForEach-Object {
    if ($_ -match '^(LIB|INCLUDE)=(.*)$') { Set-Item "env:$($Matches[1])" $Matches[2] }
}
$env:BLOOD_CC = Join-Path $BloodHome 'llvm\bin\clang.exe'
$env:PATH = "$(Join-Path $BloodHome 'llvm\bin');$env:PATH"
# キャッシュは作業ツリーの外に置く (Blood は中に置くことを拒む)。
if (-not $env:BLOOD_CACHE_DIR) { $env:BLOOD_CACHE_DIR = Join-Path ([IO.Path]::GetTempPath()) 'redminecli-blood-cache' }
if ($Clean -and (Test-Path $env:BLOOD_CACHE_DIR)) { Remove-Item -Recurse -Force $env:BLOOD_CACHE_DIR }

Push-Location $root
try {
    switch ($Command) {
        'lock' { & $blood pkg lock }
        'fetch' { & $blood pkg fetch }
        'check' { & $blood check }
        'lint' { & $blood lint }
        'test' { & $blood test }
        'build' {
            & $blood pkg fetch
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
            $time = Measure-Command { & $blood build redmine.main --opt z --lto full -o redmine.exe | Out-Host }
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
            '{0:N0} bytes, {1:N1} s' -f (Get-Item redmine.exe).Length, $time.TotalSeconds
        }
    }
    exit $LASTEXITCODE
} finally { Pop-Location }
