# ============================================================================
# run-multiplayer-tests.ps1 —— #11 联机打印的纯逻辑测试（不需要游戏、不联网、不动游戏目录）
#
#   编译 tool\src\Multiplayer.cs + tool\tests\MultiplayerNetTest.cs 成一个临时控制台程序并运行。
#   Multiplayer.cs 刻意不依赖 Terraria / XNA，所以下面三件事能脱离游戏验证：
#     · 主机判定：netMode/dedServ/isHostAndPlay → 角色 + 是否放行（单人/进别人房/房主/专用服务端）
#     · 同步攒批：N 个坐标合并后的矩形必须覆盖全部坐标，且数量比逐格少、边界与单边长度合法
#     · 配置容错：ProjectionMod.json 缺失/坏值/类型不对 → 一律关（false），不抛异常
#
#   用法：pwsh -NoProfile -File tool\tests\run-multiplayer-tests.ps1
#   退出码：0 = 全部通过，1 = 有失败项（有失败项时脚本会 throw）
# ============================================================================
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$here  = $PSScriptRoot
$srcDir = Join-Path (Split-Path $here -Parent) 'src'
$sources = @(
  (Join-Path $srcDir 'Multiplayer.cs')
)
$test  = Join-Path $here 'MultiplayerNetTest.cs'
$objDir = Join-Path $here 'obj\multiplayer'
$exe   = Join-Path $objDir 'MultiplayerNetTest.exe'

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
if ($code -ne 0) { throw "#11 联机打印测试失败（退出码 $code）" }
Write-Output ''
Write-Output '#11 联机打印（主机判定 / 同步攒批 / 配置）测试全部通过。'
