# ============================================================================
# run-bosspath-tests.ps1 —— Boss 轨迹预测（Tier 0）的纯逻辑测试（不需要游戏、不动游戏目录）
#
#   第一步：编译 tool\src\BossPathMath.cs + tool\tests\BossPathMathTest.cs 成临时控制台程序并运行
#             · 15 Hz 节流（60 帧 → 15 次，间隔严格 4 帧）
#             · 90 帧轨迹连续性（正常曲线通过；跳变/NaN/Infinity/点数不足 全部抓到且下标正确）
#             · 时间渐隐（近粗亮、远细暗，严格单调）
#   第二步：把测试程序打印出来的 `clonefields: a,b,c` 清单，用 Mono.Cecil 对着**真实 Terraria.exe**
#            （优先游戏目录 1.4.6.2，没有就用 tool\build\Terraria.exe 1.4.5.8）逐个核对：
#            每一项都必须是 Terraria.NPC 或基类 Terraria.Entity 上的公有实例字段，
#            且关键项的类型要和代码里的假设一致（ai=Single[]、velocity=Vector2、boss=Boolean…）。
#            —— 这就是“影子克隆字段完整性”在无游戏环境下能做到的最强证据。
#
#   用法：pwsh -NoProfile -File tool\tests\run-bosspath-tests.ps1
#   退出码：0 = 全部通过，1 = 有失败项
# ============================================================================
[CmdletBinding()]
param(
  [string]$GameDir = 'D:\steam\steamapps\common\Terraria'
)

$ErrorActionPreference = 'Stop'
$here   = $PSScriptRoot
$tool   = Split-Path $here -Parent
$srcDir = Join-Path $tool 'src'
$sources = @(Join-Path $srcDir 'BossPathMath.cs')
$test    = Join-Path $here 'BossPathMathTest.cs'
$objDir  = Join-Path $here 'obj\bosspath'
$exe     = Join-Path $objDir 'BossPathMathTest.exe'
$xna     = Join-Path $tool 'xna\Microsoft.Xna.Framework.dll'
$cecil   = Join-Path $tool 'Mono.Cecil.dll'

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc))      { throw "找不到 csc.exe: $csc" }
if (-not (Test-Path -LiteralPath $xna))      { throw "找不到 XNA 引用: $xna" }
if (-not (Test-Path -LiteralPath $test))     { throw "找不到测试源: $test" }
foreach ($s in $sources) { if (-not (Test-Path -LiteralPath $s)) { throw "找不到源文件: $s" } }

if (Test-Path -LiteralPath $objDir) { Remove-Item -LiteralPath $objDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $objDir | Out-Null

# /langversion:5 —— 与 build.ps1 一致（.NET Framework 4.0 编译器，C# 5 语法）
$cscArgs = @('/nologo', '/target:exe', '/platform:x86', '/optimize+', '/debug-', '/langversion:5',
  "/reference:$xna", "/out:$exe") + $sources + @($test)
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) { throw "测试程序编译失败（退出码 $LASTEXITCODE）" }

$out = & $exe
$code = $LASTEXITCODE
$out | ForEach-Object { Write-Host $_ }
if ($code -ne 0) { throw "BossPathMath 单元测试失败（退出码 $code）" }

# ----------------------------------------------------------------- 第二步：克隆字段核对
$fieldLine = @($out | Where-Object { "$_" -like 'clonefields:*' })
if ($fieldLine.Count -ne 1) { throw "测试程序没有输出 clonefields 清单（拿到 $($fieldLine.Count) 行）" }
$fields = @(("$($fieldLine[0])" -replace '^clonefields:\s*', '').Split(',') | ForEach-Object { $_.Trim() } | Where-Object { $_ })
Write-Host ""
Write-Host ("克隆字段核对：{0} 项，对着真实 Terraria.exe 逐个查" -f $fields.Count)

if (-not ('Mono.Cecil.AssemblyDefinition' -as [type])) { Add-Type -Path $cecil }

$exePath = Join-Path $GameDir 'Terraria.exe'
$version = '游戏目录 1.4.6.2'
if (-not (Test-Path -LiteralPath $exePath)) {
  $exePath = Join-Path $tool 'build\Terraria.exe'
  $version = 'tool\build 1.4.5.8（游戏目录里没有 Terraria.exe，降级核对）'
  Write-Host ("  [注意] 游戏目录无 Terraria.exe，改用 {0}" -f $exePath) -ForegroundColor Yellow
}
$asm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($exePath)
Write-Host ("  目标程序集: {0}（{1}，产品版本 {2}）" -f $exePath, $version, $asm.Name.Version)

# 关键项的类型必须和代码假设一致，防止游戏更新后“字段还在、类型变了”
$expectType = @{
  'ai'        = 'Single[]'
  'localAI'   = 'Single[]'
  'velocity'  = 'Vector2'
  'position'  = 'Vector2'
  'oldPosition' = 'Vector2'
  'oldVelocity' = 'Vector2'
  'target'    = 'Int32'
  'life'      = 'Int32'
  'lifeMax'   = 'Int32'
  'realLife'  = 'Int32'
  'type'      = 'Int32'
  'boss'      = 'Boolean'
  'width'     = 'Int32'
  'height'    = 'Int32'
  'rotation'  = 'Single'
  'spriteDirection' = 'Int32'
  'buffType'  = 'Int32[]'
  'buffTime'  = 'Int32[]'
  'immune'    = 'Int32[]'
}

function Find-Field([Mono.Cecil.TypeDefinition]$type, [string]$name) {
  $t = $type
  while ($t -ne $null) {
    foreach ($f in $t.Fields) { if ($f.Name -eq $name) { return $f } }
    if ($t.BaseType -eq $null) { break }
    try { $t = $t.BaseType.Resolve() } catch { break }
  }
  return $null
}

$npc = $null
foreach ($m in $asm.Modules) { $npc = $m.GetType('Terraria.NPC'); if ($npc) { break } }
if (-not $npc) { throw "Terraria.exe 里找不到 Terraria.NPC" }

$problems = New-Object System.Collections.Generic.List[string]
$found = 0
foreach ($name in $fields) {
  $f = Find-Field $npc $name
  if (-not $f) {
    $problems.Add("字段不存在: $name") | Out-Null
    continue
  }
  if (-not $f.IsPublic)      { $problems.Add("字段不是 public: $name（$($f.FieldType.Name)）") | Out-Null; continue }
  if ($f.IsStatic)           { $problems.Add("字段是 static: $name") | Out-Null; continue }
  if ($expectType.ContainsKey($name)) {
    $want = $expectType[$name]
    $got  = $f.FieldType.Name
    if ($got -ne $want) {
      $problems.Add("类型不符: $name 期望 $want 实际 $got") | Out-Null
      continue
    }
  }
  $found++
}

if ($problems.Count -gt 0) {
  Write-Host ("  [失败] {0} 项问题：" -f $problems.Count) -ForegroundColor Red
  $problems | ForEach-Object { Write-Host ("    - " + $_) -ForegroundColor Red }
  $asm.Dispose()
  throw ("克隆字段核对失败: " + ($problems -join ' | '))
}
$asm.Dispose()
Write-Host ("  [通过] {0}/{1} 个字段全部存在于 Terraria.NPC（含继承自 Entity 的公有实例字段），关键类型一致" -f $found, $fields.Count) -ForegroundColor Green

Write-Output ''
Write-Output 'BossPathMath 单元测试 + 影子克隆字段核对 全部通过。'
