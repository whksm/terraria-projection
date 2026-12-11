# ============================================================================
# run-format-tests.ps1 —— .bp 文本格式的“前后兼容”测试（不需要游戏、不动游戏目录）
#
#   编译 tool\src\Blueprint.cs + tool\tests\BlueprintFormatTest.cs 成一个临时控制台程序并运行。
#   Blueprint.cs 不依赖 Terraria / XNA，所以可以脱离游戏单独验证解析/序列化。
#
#   用法：pwsh -NoProfile -File tool\tests\run-format-tests.ps1
#   退出码：0 = 全部通过，1 = 有失败项（有失败项时脚本会 throw）
# ============================================================================
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$repo = Split-Path (Split-Path $here -Parent) -Parent
$src  = Join-Path $repo 'tool\src\Blueprint.cs'
$test = Join-Path $here 'BlueprintFormatTest.cs'
$objDir = Join-Path $here 'obj'
$exe  = Join-Path $objDir 'BlueprintFormatTest.exe'

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw "找不到 csc.exe: $csc" }
if (-not (Test-Path -LiteralPath $src))  { throw "找不到 Blueprint.cs: $src" }
if (-not (Test-Path -LiteralPath $test)) { throw "找不到测试源: $test" }

if (Test-Path -LiteralPath $objDir) { Remove-Item -LiteralPath $objDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $objDir | Out-Null

# /langversion:5 —— 与 build.ps1 一致（.NET Framework 4.0 编译器，C# 5 语法）
& $csc /nologo /target:exe /platform:x86 /optimize+ /debug- /langversion:5 /out:"$exe" $src $test
if ($LASTEXITCODE -ne 0) { throw "测试程序编译失败（退出码 $LASTEXITCODE）" }

& $exe (Join-Path $objDir 'work')
$code = $LASTEXITCODE
if ($code -ne 0) { throw ".bp 格式兼容测试失败（退出码 $code）" }
Write-Output ''
Write-Output '格式兼容测试全部通过。'
