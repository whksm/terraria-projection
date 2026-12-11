// PrinterSave.cs —— 打印机断点续打状态（游戏目录 ProjectionMod.printer.json）
//
// 存什么：上次的蓝图路径、锚点、打印范围、上次是否在打、哪个世界、保存时间。
// 存在哪：游戏目录（和 .bp / .log 放一起，玩家好找、好删）。
//
// ★ 容错是硬要求：文件被玩家手动改坏、写盘写到一半断电、字段缺一半、类型不对、
//   整个文件不是 JSON —— 一律「当成没有状态」，返回 null，绝不抛异常、绝不崩游戏。
//   这里手写了一个只认「扁平的 key: value 对象」的小解析器（.NET Framework 4.0 没有
//   System.Text.Json，也不想为一个小文件引入第三方库）。
//
// 环境里没有 Terraria / XNA 依赖 → tool\tests\run-printer-tests.ps1 可以脱离游戏测它。
// 兼容 .NET Framework 4.0（C# 5 语法）。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace ProjectionMod
{
    public sealed class PrinterSave
    {
        public const int CurrentVersion = 1;

        /// <summary>单文件最大字节数：超过就当损坏（正常内容不到 1 KB）。</summary>
        public const int MaxBytes = 64 * 1024;

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        public int Version = CurrentVersion;
        public string SavedAt = "";          // yyyy-MM-dd HH:mm:ss
        public string WorldName = "";        // 世界名：换地图时不把别的地图的锚点套过来
        public string BlueprintPath = "";
        public int OriginX;
        public int OriginY;
        public PrintRange Range = new PrintRange();
        public bool WasPrinting;             // 上次是否在打（只用于提示，恢复后一律从“关”开始）

        /// <summary>
        /// 读状态文件。文件不存在 / 读不动 / 不是合法 JSON / 关键字段缺失 → 返回 null，不抛异常。
        /// 字段缺一部分不算损坏：缺的用默认值（“没有范围”“没在打”），能恢复多少恢复多少。
        /// </summary>
        public static PrinterSave Load(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return null;
                if (!File.Exists(path)) return null;

                FileInfo fi = new FileInfo(path);
                if (fi.Length <= 0 || fi.Length > MaxBytes) return null;

                string text = File.ReadAllText(path, Encoding.UTF8);
                return FromJson(text);
            }
            catch
            {
                return null;   // 权限/占用/IO 错误：当成没有状态
            }
        }

        /// <summary>从 JSON 文本解析（供测试与 Load 共用）。非法内容返回 null。</summary>
        public static PrinterSave FromJson(string text)
        {
            if (text == null) return null;
            Dictionary<string, string> map = ParseFlatObject(text);
            if (map == null) return null;
            if (map.Count == 0) return null;                  // 空对象 {} 也算没有状态

            PrinterSave s = new PrinterSave();
            s.Version = GetInt(map, "version", CurrentVersion);
            s.SavedAt = GetString(map, "savedAt", "");
            s.WorldName = GetString(map, "world", "");
            s.BlueprintPath = GetString(map, "blueprint", "");
            s.OriginX = GetInt(map, "originX", 0);
            s.OriginY = GetInt(map, "originY", 0);
            s.WasPrinting = GetBool(map, "wasPrinting", false);

            bool hasRange = GetBool(map, "hasRange", false);
            if (hasRange)
            {
                int x0 = GetInt(map, "rangeX0", 0);
                int y0 = GetInt(map, "rangeY0", 0);
                int x1 = GetInt(map, "rangeX1", 0);
                int y1 = GetInt(map, "rangeY1", 0);
                // 归一化：文件里写反了也不影响使用
                s.Range.Set(x0, y0, x1, y1);
            }
            return s;
        }

        /// <summary>序列化成 JSON 文本（2 空格缩进，玩家打开也能看懂）。</summary>
        public string ToJson()
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\r\n");
            sb.Append("  \"version\": ").Append(Version).Append(",\r\n");
            sb.Append("  \"savedAt\": \"").Append(Escape(SavedAt)).Append("\",\r\n");
            sb.Append("  \"world\": \"").Append(Escape(WorldName)).Append("\",\r\n");
            sb.Append("  \"blueprint\": \"").Append(Escape(BlueprintPath)).Append("\",\r\n");
            sb.Append("  \"originX\": ").Append(OriginX).Append(",\r\n");
            sb.Append("  \"originY\": ").Append(OriginY).Append(",\r\n");
            sb.Append("  \"hasRange\": ").Append(Range.Has ? "true" : "false").Append(",\r\n");
            sb.Append("  \"rangeX0\": ").Append(Range.Has ? Range.X0 : 0).Append(",\r\n");
            sb.Append("  \"rangeY0\": ").Append(Range.Has ? Range.Y0 : 0).Append(",\r\n");
            sb.Append("  \"rangeX1\": ").Append(Range.Has ? Range.X1 : 0).Append(",\r\n");
            sb.Append("  \"rangeY1\": ").Append(Range.Has ? Range.Y1 : 0).Append(",\r\n");
            sb.Append("  \"wasPrinting\": ").Append(WasPrinting ? "true" : "false").Append("\r\n");
            sb.Append("}\r\n");
            return sb.ToString();
        }

        /// <summary>
        /// 写状态文件（先写 .tmp 再顶替，避免写一半留下半个 JSON）。
        /// 返回 false = 没写成（目录只读/被占用），调用方只记日志，不重试、不报错。
        /// </summary>
        public bool Save(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string json = ToJson();
            string tmp = null;
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                tmp = path + ".tmp";
                File.WriteAllText(tmp, json, Utf8);
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
                return true;
            }
            catch
            {
                // 顶替失败（杀软占用等）：退回直接覆盖写，尽量别丢状态
                bool ok = false;
                try { File.WriteAllText(path, json, Utf8); ok = true; } catch { }
                try { if (tmp != null && File.Exists(tmp)) File.Delete(tmp); } catch { }
                return ok;
            }
        }

        /// <summary>删除状态文件（清除入口 / --printer-reset）。没有文件也算成功。</summary>
        public static bool Delete(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return false;
                if (!File.Exists(path)) return true;
                File.Delete(path);
                // 顺手清掉可能残留的临时文件
                try { if (File.Exists(path + ".tmp")) File.Delete(path + ".tmp"); } catch { }
                return true;
            }
            catch
            {
                return false;
            }
        }

        // ================= 手写的最小 JSON 解析（只认扁平对象） =================

        /// <summary>解析 `{ "key": value, ... }`：字符串/数字/true/false/null；嵌套对象与数组跳过。</summary>
        private static Dictionary<string, string> ParseFlatObject(string text)
        {
            Dictionary<string, string> map = new Dictionary<string, string>();
            int i = 0;
            SkipWs(text, ref i);
            if (i >= text.Length || text[i] != '{') return null;
            i++;

            while (true)
            {
                SkipWs(text, ref i);
                if (i >= text.Length) return null;                 // 截断（写一半断电）
                char ch = text[i];
                if (ch == '}') return map;
                if (ch == ',') { i++; continue; }
                if (ch != '"') return null;                        // 非法 token

                string key = ReadString(text, ref i);
                if (key == null) return null;
                SkipWs(text, ref i);
                if (i >= text.Length || text[i] != ':') return null;
                i++;
                SkipWs(text, ref i);

                string val;
                if (!ReadValue(text, ref i, out val)) return null;
                if (key.Length > 0 && key.Length <= 64 && val != null) map[key] = val;

                SkipWs(text, ref i);
                if (i < text.Length && text[i] == ',') { i++; continue; }
                if (i < text.Length && text[i] == '}') return map;
                return null;
            }
        }

        private static void SkipWs(string t, ref int i)
        {
            while (i < t.Length)
            {
                char c = t[i];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '\uFEFF') i++;
                else break;
            }
        }

        /// <summary>读一个 JSON 字符串（含转义）；失败返回 null。</summary>
        private static string ReadString(string t, ref int i)
        {
            if (i >= t.Length || t[i] != '"') return null;
            i++;
            StringBuilder sb = new StringBuilder();
            while (i < t.Length)
            {
                char c = t[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\')
                {
                    sb.Append(c);
                    continue;
                }
                if (i >= t.Length) return null;
                char e = t[i++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 > t.Length) return null;
                        int code;
                        if (!int.TryParse(t.Substring(i, 4), NumberStyles.HexNumber,
                                CultureInfo.InvariantCulture, out code)) return null;
                        sb.Append((char)code);
                        i += 4;
                        break;
                    default: return null;                       // 不认识的转义 = 坏文件
                }
                if (sb.Length > 4096) return null;               // 明显不对劲
            }
            return null;                                         // 到末尾还没收尾
        }

        /// <summary>读一个 JSON 值，统一转成字符串（数字保留原文）；嵌套结构跳过。</summary>
        private static bool ReadValue(string t, ref int i, out string value)
        {
            value = null;
            if (i >= t.Length) return false;
            char c = t[i];

            if (c == '"') { value = ReadString(t, ref i); return value != null; }

            if (c == '{' || c == '[')
            {
                // 跳过嵌套结构（本文件用不到，但别人手写加了也不该让整份状态作废）
                char open = c;
                char close = c == '{' ? '}' : ']';
                int depth = 0;
                while (i < t.Length)
                {
                    char d = t[i];
                    if (d == '"') { if (ReadString(t, ref i) == null) return false; continue; }
                    if (d == open) depth++;
                    else if (d == close)
                    {
                        depth--;
                        if (depth <= 0) { i++; value = ""; return true; }
                    }
                    i++;
                }
                return false;
            }

            int start = i;
            while (i < t.Length)
            {
                char d = t[i];
                if (d == ',' || d == '}' || d == ']' || d == '\r' || d == '\n' || d == ' ' || d == '\t') break;
                i++;
            }
            string token = t.Substring(start, i - start).Trim();
            if (token.Length == 0 || token.Length > 64) return false;
            value = token;
            return true;
        }

        private static int GetInt(Dictionary<string, string> map, string key, int def)
        {
            string v;
            if (!map.TryGetValue(key, out v) || v == null) return def;
            int n;
            if (!int.TryParse(v.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) return def;
            return n;
        }

        private static bool GetBool(Dictionary<string, string> map, string key, bool def)
        {
            string v;
            if (!map.TryGetValue(key, out v) || v == null) return def;
            string s = v.Trim();
            if (string.Compare(s, "true", true) == 0) return true;
            if (string.Compare(s, "false", true) == 0) return false;
            int n;
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) return n != 0;
            return def;
        }

        private static string GetString(Dictionary<string, string> map, string key, string def)
        {
            string v;
            if (!map.TryGetValue(key, out v) || v == null) return def;
            return v;
        }

        /// <summary>JSON 字符串转义（反斜杠与引号是路径里最常见的两个）。</summary>
        private static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }
    }
}
