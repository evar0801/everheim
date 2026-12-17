// サーバーが配る cfg の値（ServerConfig.Register で登録された値が読む ConfigEntry）を、値を1つずつ揺らして機械で決める。
// 登録された関数を全部呼んで控え → 1つの値を変える → もう一度全部呼ぶ → 変わった登録名がその値を読んでいる → 値を戻す。
// 出力は JSON（section・key・登録名）。tools/checks/check_cfg_drift.py が読む。
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection; using System.Text; using BepInEx.Configuration;
static class ServerKeys {
  public static void Write(Assembly asm, ConfigFile cf, string outPath){
    var sc = asm.GetType("Everheim.ServerConfig");
    var providers = (System.Collections.IEnumerable)sc.GetField("Providers", BindingFlags.NonPublic|BindingFlags.Static).GetValue(null);
    var list = new List<KeyValuePair<string,Func<string>>>();
    foreach (var o in providers) list.Add((KeyValuePair<string,Func<string>>)o);
    Func<string[]> eval = () => list.Select(kv => { try { return kv.Value(); } catch (Exception e){ return "!" + e.GetType().Name; } }).ToArray();
    var baseVals = eval();
    int errs = baseVals.Count(v => v.StartsWith("!"));
    var entries = cf.Keys.Select(k => cf[k]).ToList();
    var sb = new StringBuilder("{\"providers\":" + list.Count + ",\"provider_errors\":" + errs + ",\"entries\":[\n");
    int distributed = 0, unsupported = 0, first = 1;
    foreach (var e in entries){
      var orig = e.BoxedValue; var hits = new HashSet<string>();
      foreach (var alt in Alternatives(orig)){
        try { e.BoxedValue = alt; } catch { continue; }
        if (Equals(e.BoxedValue, orig)) continue;   // 範囲で切られて変わらなかった
        var now = eval();
        for (int i = 0; i < list.Count; i++) if (now[i] != baseVals[i]) hits.Add(list[i].Key);
        break;
      }
      try { e.BoxedValue = orig; } catch {}
      if (Alternatives(orig).Count == 0) unsupported++;
      if (hits.Count > 0) distributed++;
      sb.Append(first == 1 ? "" : ",\n"); first = 0;
      sb.Append("{\"section\":" + J(e.Definition.Section) + ",\"key\":" + J(e.Definition.Key) + ",\"type\":" + J(e.SettingType.Name) + ",\"providers\":[" + string.Join(",", hits.OrderBy(x => x).Select(J)) + "]}");
    }
    sb.Append("\n],\"distributed\":" + distributed + ",\"unsupported\":" + unsupported + "}\n");
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath)));
    File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
    System.Console.WriteLine($"server keys: 登録={list.Count}（呼ぶと落ちる={errs}） cfg の値={entries.Count} 配る={distributed} 揺らせない型={unsupported} → {outPath}");
  }

  // 値を変える候補（範囲で切られたときのために2つ）
  static List<object> Alternatives(object v){
    switch (v){
      case bool b: return new List<object>{ !b };
      case int i: return new List<object>{ i + 1, i - 1 };
      case long l: return new List<object>{ l + 1, l - 1 };
      case float f: return new List<object>{ f + 0.37f, f - 0.37f, f * 0.5f };
      case double d: return new List<object>{ d + 0.37, d - 0.37, d * 0.5 };
      case string s: return new List<object>{ s + "_x", "" };
    }
    if (v != null && v.GetType().IsEnum){
      var vals = Enum.GetValues(v.GetType()).Cast<object>().Where(x => !x.Equals(v)).Take(2).ToList();
      return vals;
    }
    return new List<object>();
  }
  static string J(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\n") + "\"";
}
