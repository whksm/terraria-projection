# ============================================================================
# format-dirt-test.ps1 —— 蓝图格式「泥土（TileID 0）+ 老文件兼容」的编辑器侧测试
#
#   做什么：从 blueprint-editor.html 里**原样提取** @core-begin/@core-end 之间的
#           解析/序列化代码，拼成一个测试页，用无头 Chrome 跑一遍，把结果写成
#           editor/_selftest/report-format.txt。
#   为什么：泥土的 TileID 是 0，而老格式 type=0 = “没有方块”，所以格式靠第 13 列
#           hasTile 区分。这里验证“老文件读进来还是老语义”“新文件带泥土能存能读回”。
#
#   用法：pwsh -File editor\_selftest\format-dirt-test.ps1
#   退出码：0 = 全过；非 0 = 有 FAIL（脚本会 throw）
#   只读写 editor/_selftest/ 内的文件（blueprint-editor.html 只读）。
# ============================================================================
$ErrorActionPreference = 'Stop'
$self = $PSScriptRoot
$editorPath = Join-Path (Split-Path $self -Parent) 'blueprint-editor.html'
$chrome = 'C:\Program Files\Google\Chrome\Application\chrome.exe'
$pagePath = Join-Path $self 'format-dirt-test.html'
$reportPath = Join-Path $self 'report-format.txt'
$profDir = Join-Path $self 'obj\chrome-format'

$html = [IO.File]::ReadAllText($editorPath, [Text.Encoding]::UTF8)
$m = [regex]::Match($html, '(?s)/\* @core-begin \*/(.*?)/\* @core-end \*/')
if (-not $m.Success) { throw '找不到 @core-begin / @core-end 标记' }
$core = $m.Groups[1].Value
Write-Host ("core     {0} 字节" -f $core.Length)

$testJs = @'
const out = []; let fail = 0;
function hdr(t) { out.push(''); out.push('=== ' + t + ' ==='); }
function ok(n, c, extra) { out.push((c ? '  PASS  ' : '  FAIL  ') + n + (extra ? '   [' + extra + ']' : '')); if (!c) fail++; }

/* ---------- 公共：按游戏端的列类型校验一行 ---------- */
function gameColsOk(line) {
  const p = line.split(',');
  if (p.length !== 12 && p.length !== 13) return '列数 ' + p.length;
  const num = (s, min, max) => {
    if (!/^[+-]?[0-9]+$/.test(s.trim())) return false;
    const n = Number(s); return n >= min && n <= max;
  };
  const intOk = [0, 1].every(i => num(p[i], -2147483648, 2147483647));
  const ushOk = num(p[2], 0, 65535) && num(p[3], 0, 65535);
  const shrOk = num(p[4], -32768, 32767) && num(p[5], -32768, 32767);
  const bytOk = num(p[6], 0, 255) && num(p[8], 0, 255) && num(p[10], 0, 255) && num(p[11], 0, 255);
  if (!intOk || !ushOk || !shrOk || !bytOk) return '字段越界';
  if (p.length === 13 && !/^[01]$/.test(p[12].trim())) return '第 13 列不是 0/1';
  return '';
}
const norm = t => String(t).replace(/\r\n/g, '\n').replace(/\n+$/, '');

/* ---- A. 老文件（12 列）逐字节往返 + hasTile 语义 ---- */
hdr('A  老文件 12 列：读入→保存 逐字节相同');
const oldBp = [
  '0,0,1,0,0,0,0,0,0,0,0,0',
  '1,0,19,0,0,0,0,0,1,0,0,0',
  '2,0,0,3,-1,-1,0,0,0,0,0,0',      // 纯墙格
  '3,0,4,0,22,0,0,0,0,0,0,0',
  '4,0,1,0,0,0,15,1,2,1,13,0'
].join('\n') + '\n';
const pa = parseBlueprint(oldBp);
ok('5 格读入、无坏行', pa.cells.size === 5 && pa.bad === 0, 'cells=' + pa.cells.size + ' bad=' + pa.bad);
ok('老文件没有泥土（dirt=0）', pa.dirt === 0, 'dirt=' + pa.dirt);
ok('type!=0 的行 hasTile=1', pa.cells.get('0,0').hasTile === 1 && pa.cells.get('3,0').hasTile === 1);
ok('纯墙格 hasTile=0（不会被当成方块）', pa.cells.get('2,0').hasTile === 0, 'hasTile=' + pa.cells.get('2,0').hasTile);
const outA = serializeCells(pa.cells);
ok('保存结果与原文件逐字节相同', norm(outA) === norm(oldBp), 'len ' + norm(outA).length + ' vs ' + norm(oldBp).length);
ok('每行都能按游戏端列类型解析', norm(outA).split('\n').every(l => gameColsOk(l) === ''),
   norm(outA).split('\n').map(gameColsOk).filter(Boolean).join(' / '));

/* ---- B. 新格式：泥土行（第 13 列） ---- */
hdr('B  新格式：type=0 + 第 13 列 = 泥土');
const dirtText = [
  '0,0,0,0,-1,-1,0,0,0,0,0,0,1',    // 泥土
  '1,0,1,0,-1,-1,0,0,0,0,0,0',      // 石块（老格式）
  '2,0,0,4,-1,-1,0,0,0,0,0,0',      // 纯墙（老格式）
  '3,0,0,3,-1,-1,0,0,1,0,0,0,1',    // 泥土 + 墙 + 斜坡
  '4,0,0,0,-1,-1,0,0,0,0,0,0,0'     // 第 13 列写 0 = 老语义（没有方块）
].join('\n') + '\n';
const pb = parseBlueprint(dirtText);
ok('泥土计到 2 格', pb.dirt === 2, 'dirt=' + pb.dirt);
const d0 = pb.cells.get('0,0');
ok('泥土格：hasTile=1 且 type=0', d0.hasTile === 1 && d0.type === 0, 'type=' + d0.type + ' hasTile=' + d0.hasTile);
ok('泥土格不是空格（isBlankCell=false）', isBlankCell(d0) === false);
ok('泥土计入方块统计', calcStats(pb.cells).tiles === 3, 'tiles=' + calcStats(pb.cells).tiles);
ok('统计里泥土 ID 是 0', calcStats(pb.cells).byType.some(x => x[0] === 0), JSON.stringify(calcStats(pb.cells).byType));
const d3 = pb.cells.get('3,0');
ok('泥土 + 斜坡：形状字段保留', d3.hasTile === 1 && d3.slope === 1 && d3.wall === 3, 'slope=' + d3.slope + ' wall=' + d3.wall);
ok('第 13 列 =0 → 没有方块（老语义）', pb.cells.get('4,0').hasTile === 0);

/* ---- C. 存→读：泥土能“重新打开” ---- */
hdr('C  泥土格 存 → 再读（等于保存后重新打开）');
const outB = serializeCells(pb.cells);
const pb2 = parseBlueprint(outB);
ok('保存输出仍是 5 行', outB.trim().split('\n').length === 5);
ok('泥土行带第 13 列 ', outB.split('\n')[0] === '0,0,0,0,-1,-1,0,0,0,0,0,0,1', outB.split('\n')[0]);
ok('纯墙行没被加第 13 列', outB.split('\n')[2] === '2,0,0,4,-1,-1,0,0,0,0,0,0', outB.split('\n')[2]);
ok('石块行没被加第 13 列', outB.split('\n')[1] === '1,0,1,0,-1,-1,0,0,0,0,0,0', outB.split('\n')[1]);
ok('再读回来仍然是 2 格泥土', pb2.dirt === 2, 'dirt=' + pb2.dirt);
let sameAll = true, diffKey = '';
for (const [k, c] of pb.cells) {
  const c2 = pb2.cells.get(k);
  if (!c2 || !cellsEqual(c, c2)) { sameAll = false; diffKey = k; break; }
}
ok('所有格子逐字段相同（含 hasTile）', sameAll, sameAll ? '' : ('first diff ' + diffKey));
ok('二次往返幂等', serializeCells(pb2.cells) === outB);
ok('带泥土的输出仍能按游戏端列类型解析', outB.trim().split('\n').every(l => gameColsOk(l) === ''),
   outB.trim().split('\n').map(gameColsOk).filter(Boolean).join(' / '));

/* ---- D. 老文件 4 / 6 列仍然可读 ---- */
hdr('D  4 列 / 6 列老文件照旧');
const pied = parseBlueprint('0,0,1,0\n1,0,18,5\n2,0,19,0,0,0\n');
ok('3 格读入', pied.cells.size === 3, 'cells=' + pied.cells.size);
ok('4 列行 hasTile=1 且帧=-1', pied.cells.get('0,0').hasTile === 1 && pied.cells.get('0,0').frameX === -1);
ok('6 列行帧读到 0,0', pied.cells.get('2,0').frameX === 0 && pied.cells.get('2,0').hasTile === 1);

/* ---- E. 画笔那一笔：泥土可按 hasTile 存下来 ---- */
hdr('E  画笔落格（paintAt 的等价操作）：泥土不会被当空格删掉');
const cellsE = new Map();
function putLike(x, y, cell) {               // 与 putCell 同一判定
  const k = cellKey(x, y);
  if (!cell || isBlankCell(cell)) cellsE.delete(k); else cellsE.set(k, cell);
}
const dirtBrush = cloneCell(emptyCell()); dirtBrush.type = 0; dirtBrush.hasTile = 1;
putLike(0, 0, dirtBrush);
const wallBrush = cloneCell(emptyCell()); wallBrush.wall = 4;      // 只放墙：hasTile=0
putLike(1, 0, wallBrush);
ok('泥土格被真正写入', cellsE.has('0,0'), 'keys=' + [...cellsE.keys()].join(' '));
ok('纯墙格也被写入', cellsE.has('1,0'));
ok('空格仍然被删掉', (() => { putLike(2, 0, cloneCell(emptyCell())); return !cellsE.has('2,0'); })());
const outE = serializeCells(cellsE);
ok('序列化后泥土行带第 13 列', outE.split('\n')[0] === '0,0,0,0,-1,-1,0,0,0,0,0,0,1', outE.split('\n')[0]);
ok('序列化后纯墙行是 12 列', outE.split('\n')[1] === '1,0,0,4,-1,-1,0,0,0,0,0,0', outE.split('\n')[1]);
ok('吸管式复制（cloneCell）保留 hasTile', cloneCell(dirtBrush).hasTile === 1 && cellsEqual(dirtBrush, cloneCell(dirtBrush)));

/* ---- F. 一键替换：石块 → 泥土 / 泥土 → 石块 ---- */
hdr('F  一键替换 0 = 泥土');
const fCells = parseBlueprint('0,0,1,0\n1,0,1,0,0,0,0,0,0,0,0,0,0\n2,0,0,5,-1,-1,0,0,0,0,0,0\n').cells;
const nToDirt = applyReplaceInPlace(fCells, 1, 0, null);
ok('石块 → 泥土 命中 2 格', nToDirt === 2, 'n=' + nToDirt);
ok('替换后是泥土（hasTile=1, type=0）', fCells.get('0,0').hasTile === 1 && fCells.get('0,0').type === 0);
ok('替换不会把纯墙格算进去', fCells.get('2,0').hasTile === 0);
const nBack = applyReplaceInPlace(fCells, 0, 38, null);
ok('泥土 → 灰砖 命中 2 格（from=0 可当源）', nBack === 2, 'n=' + nBack);
ok('替换后 hasTile 仍为 1', fCells.get('0,0').hasTile === 1 && fCells.get('0,0').type === 38);

/* ---- G. 混合文件：泥土 + 老行 + 坏行 ---- */
hdr('G  混合文件（泥土 + 老格式 + 坏行）');
const mixText = [
  '# 注释',
  '0,0,1,0',
  '1,0,0,0,-1,-1,0,0,0,0,0,0,1',
  '2,0,0,7,-1,-1,0,0,0,0,0,0',
  '3,0,70000,0',
  ''
].join('\n');
const pm = parseBlueprint(mixText);
ok('有效 3 格、坏行 1 行', pm.cells.size === 3 && pm.bad === 1, 'cells=' + pm.cells.size + ' bad=' + pm.bad);
ok('泥土 1 格', pm.dirt === 1, 'dirt=' + pm.dirt);
const outM = serializeCells(pm.cells);
ok('混合文件保存后逐行符合预期',
   outM === '0,0,1,0,-1,-1,0,0,0,0,0,0\n1,0,0,0,-1,-1,0,0,0,0,0,0,1\n2,0,0,7,-1,-1,0,0,0,0,0,0\n',
   outM.replace(/\n/g, ' | '));

/* ---- 收尾 ---- */
out.push('');
out.push('=========================================');
out.push(fail === 0 ? ('RESULT: ALL PASS (' + out.filter(l => l.indexOf('PASS') >= 0).length + ' checks)')
                    : ('RESULT: ' + fail + ' FAILED'));
out.push('=========================================');
document.getElementById('out').textContent = out.join('\n');
document.title = fail === 0 ? 'SELFTEST-OK' : 'SELFTEST-FAIL';
'@

$page = @"
<!doctype html>
<html lang="zh-CN"><head><meta charset="utf-8"><title>SELFTEST</title>
<style>body{background:#0b0e12;color:#cfe;font:12px/1.5 Consolas,monospace;padding:14px}pre{white-space:pre-wrap}</style>
</head><body><pre id="out">running...</pre>
<script>
$core
</script>
<script>
window.onerror = function (msg, src, line, col, err) {
  var pre = document.getElementById('out');
  pre.textContent = 'HARNESS ERROR: ' + msg + ' @line ' + line + (err && err.stack ? ('\n' + err.stack) : '');
  document.title = 'SELFTEST-ERROR';
};
$testJs
</script>
</body></html>
"@
[IO.File]::WriteAllText($pagePath, $page, (New-Object Text.UTF8Encoding($false)))
Write-Host ("page     {0} 字节 -> {1}" -f $page.Length, $pagePath)

if (-not (Test-Path $chrome)) { throw "找不到 Chrome: $chrome" }
if (Test-Path $profDir) { Remove-Item $profDir -Recurse -Force -ErrorAction SilentlyContinue }
New-Item -ItemType Directory -Force -Path $profDir | Out-Null

$uri = ([uri]$pagePath).AbsoluteUri
$dom = & $chrome --headless=new --disable-gpu --no-first-run --no-default-browser-check `
       --user-data-dir="$profDir" --window-size=1400,900 --virtual-time-budget=5000 --dump-dom $uri 2>$null | Out-String
Remove-Item $profDir -Recurse -Force -ErrorAction SilentlyContinue

$mm = [regex]::Match($dom, '(?s)<pre id="out">(.*?)</pre>')
if (-not $mm.Success) {
  $t = [regex]::Match($dom, '<title>(.*?)</title>')
  throw ("没能从 DOM 里取到 <pre id=out>（DOM 长度 {0}，title={1}）" -f $dom.Length, ($(if ($t.Success) { $t.Groups[1].Value } else { '?' })))
}
$report = $mm.Groups[1].Value -replace '&lt;', '<' -replace '&gt;', '>' -replace '&amp;', '&' -replace '&quot;', '"'
[IO.File]::WriteAllText($reportPath, $report, (New-Object Text.UTF8Encoding($false)))
Write-Host '---- 格式测试报告 ----'
Write-Host $report
if ($report -match 'RESULT:\s*(\d+)\s*FAILED') { throw ("格式测试失败：{0} 项（详见 {1}）" -f $Matches[1], $reportPath) }
if ($report -notmatch 'RESULT:\s*ALL PASS') { throw ("格式测试没有给出 ALL PASS，详见 {0}" -f $reportPath) }
Write-Host ''
Write-Host ("全部通过，报告已写入 {0}" -f $reportPath)
