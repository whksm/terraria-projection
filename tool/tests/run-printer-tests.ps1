# ============================================================================
# run-printer-tests.ps1 —— #8 打印选区 / 断点续打的纯逻辑测试（不需要游戏、不动游戏目录）
#
#   编译 tool\src\Blueprint.cs + PrintRange.cs + PrinterSave.cs + tool\tests\PrinterRangeTest.cs
#   成一个临时控制台程序并运行。这三个源文件都不依赖 Terraria / XNA，所以能脱离游戏验证：
#     · 100x100 蓝图 + 中间 10x10 范围 → 候选格必须全落在范围内（分层 + 范围是“与”关系）
#     · 状态文件正常写入→读回一致；字段缺失/类型不对/非法内容 → 降级或当成没有，不抛异常
#
#   用法：pwsh -NoProfile -File tool\tests\run-printer-tests.ps1
#   退出码：0 = 全部通过，1 = 有失败项（有失败项时脚本会 throw）
# ============================================================================
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$here  = $PSScriptRoot
$srcDir = Join-Path (Split-Path $here -Parent) 'src'
$sources = @(
  (Join-Path $srcDir 'Blueprint.cs'),
  (Join-Path $srcDir 'PrintRange.cs'),
  (Join-Path $srcDir 'PrinterSave.cs')
)
$test  = Join-Path $here 'PrinterRangeTest.cs'
$objDir = Join-Path $here 'obj\printer'
$exe   = Join-Path $objDir 'PrinterRangeTest.exe'

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw "找不到 csc.exe: $csc" }
foreach ($s in $sources) { if (-not (Test-Path -LiteralPath $s)) { throw "找不到源文件: $s" } }
if (-not (Test-Path -LiteralPath $test)) { throw "找不到测试源: $test" }

if (Test-Path -LiteralPath $objDir) { Remove-Item -LiteralPath $objDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $objDir | Out-Null

# /langversion:5 —— 与 build.ps1 一致（.NET Framework 4.0 编译器，C# 5 语法）
$cscArgs = @('/nologo', '/target:exe', '/platform:x86', '/optimize+', '/debug-', '/langversion:5', "/out:$exe") +
        $sources + @($test)
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "测试程序编译失败（退出码 $LASTEXITCODE）" }

& $exe (Join-Path $objDir 'work')
$code = $LASTEXITCODE
if ($code -ne 0) { throw "#8 打印选区/断点续打测试失败（退出码 $code）" }
Write-Output ''
Write-Output '#8 打印选区 / 暂停继续 / 断点续打 测试全部通过。'
