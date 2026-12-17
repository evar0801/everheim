using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// サーバー権威の設定配布。CLLC が ServerSync でやっていたことを、
    /// **バニラの GlobalKeys** だけで置き換える（DECISIONS [V-040] / knowledge/vanilla-config-sync）。
    ///
    /// なぜ ServerSync を使わないか:
    ///   ServerSync は ZRoutedRpc.Everybody（1.0 で const 化）に乗っており、
    ///   18 mod が壊れた震源そのもの。GlobalKeys は **1.0 のワールド修飾子が公式に使っている道**で、
    ///   RPC 登録も ZPackage の組み立ても要らない。
    ///
    /// 実測で確認した足場（refs/dumps/assembly_valheim_1.0.txt）:
    ///   ZoneSystem::SetGlobalKey       Void (String)                    : Public
    ///   ZoneSystem::GetGlobalKey       Boolean (String, String&amp;)        : Public
    ///   ZoneSystem::RemoveGlobalKey    Void (String)                    : Public
    ///   ZoneSystem::m_globalKeysValues Dictionary&lt;String,String&gt;  : Public   ← 読みはここを直接見る
    ///   ZoneSystem::GetKeyValue        String (String, String&amp;, GlobalKeys&amp;) : Public, Static
    ///
    /// 🔴 **2026-09-18 に配布の故障を直した**（敵対レビュー B-1・[V-158]）。それまでサーバーの値は一度も届いていなかった。
    ///   assembly_valheim を逆コンパイルすると、`ZoneSystem.GlobalKeyAdd` は
    ///   ①文字列**全体を小文字化**し ②**最初の空白**で「名前」と「値」に分ける（`GetKeyValue`）。
    ///   旧形式 `everheim_cfg=...` は空白が無い（または途中の空白で切れる）ので、`everheim_cfg` という名前で引けなかった。
    ///
    /// 形式（新）: `everheim_cfg <16進>` の1本。
    ///   ・区切りは空白（バニラの流儀）。
    ///   ・中身 `k1:v1;k2:v2;...`（UTF-8）を**16進に包む**。小文字化されても壊れない（base64 は大小を区別するので不可）。
    ///   ・名前は小文字で引く（`m_globalKeysValues` のキーは小文字化済み）。
    ///   ・サーバー→クライアントの配送はバニラがやる（接続時に全キーを送り、受け取った側で1本ずつ登録し直す）。
    ///
    /// 🔴 ワールドに入った瞬間（`ZNetScene.Awake` 等）はまだキーが届いていないことがある。
    ///    そこで1回だけ読む処理は、手元の値に落ちる（BossFights / TrollCombat の Enabled がそう）。
    /// </summary>
    internal static class ServerConfig
    {
        /// <summary>GlobalKeys に載せるキー名（小文字）。値は空白の右側に16進で入る。</summary>
        public const string KeyName = "everheim_cfg";

        // 各モジュールが「自分の設定をどう文字列にするか」を登録する。
        // 司令塔（この class）だけが GlobalKeys を触る＝書き手が1つに閉じる。
        private static readonly List<KeyValuePair<string, Func<string>>> Providers =
            new List<KeyValuePair<string, Func<string>>>();

        // 直近にパースした payload。文字列が変わったときだけ作り直す（毎フレーム呼ばれても軽い）。
        private static string _cachedRaw;
        private static Dictionary<string, string> _cached = new Dictionary<string, string>();

        /// <summary>ローカル設定の値を文字列にして返す関数を登録する。サーバーだけが使う。</summary>
        public static void Register(string key, Func<string> valueProvider)
        {
            // 🔴 名前が重なると、読み戻しで後の値が前の値を上書きし、片方の設定が配られない（2026-10-30 に dnOn・mgOn・spOn の3組が並行の作業で重なった）。
            for (int i = 0; i < Providers.Count; i++)
                if (Providers[i].Key == key)
                    Plugin.Log.LogError($"[Everheim] サーバー設定の名前 '{key}' が重複している。片方の設定が配られないので、新しく足した方の名前を変える。");
            Providers.Add(new KeyValuePair<string, Func<string>>(key, valueProvider));
        }

        /// <summary>
        /// サーバー（またはシングルプレイのホスト）なら、自分の設定を GlobalKeys へ焼く。
        /// クライアントは何もしない（サーバーが配った値をそのまま読む）。
        /// </summary>
        public static void PublishIfServer()
        {
            ZoneSystem zs = ZoneSystem.instance;
            if (zs == null)
                return;

            ZNet znet = ZNet.instance;
            if (znet == null || !znet.IsServer())
                return;

            var sb = new StringBuilder();
            var sent = new List<KeyValuePair<string, string>>(Providers.Count);
            for (int i = 0; i < Providers.Count; i++)
            {
                string value;
                try
                {
                    value = Providers[i].Value();
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"[Everheim] 設定 '{Providers[i].Key}' の書き出しに失敗: {e.Message}");
                    continue;
                }

                if (value == null)
                    continue;

                if (sb.Length > 0)
                    sb.Append(';');
                sb.Append(Providers[i].Key).Append(':').Append(Escape(value));
                sent.Add(new KeyValuePair<string, string>(Providers[i].Key, value));
            }

            string payload = sb.ToString();
            string hex = ToHex(payload);

            // 設定を読み直したのに中身が同じなら配り直さない（保存のたびに全員へ送らない）
            string now;
            if (zs.m_globalKeysValues != null && zs.m_globalKeysValues.TryGetValue(KeyName, out now) && now == hex)
            {
                Plugin.Log.LogInfo($"[Everheim] サーバー設定は配ってある物と同じ（{Providers.Count} 項目）。配り直さない");
                return;
            }

            // 🔴 GlobalKeys はワールドセーブに蓄積する。旧形式（everheim_cfg=...）の行も含めて先に消す。
            RemoveExisting(zs);

            zs.SetGlobalKey(KeyName + " " + hex);
            Plugin.Log.LogInfo($"[Everheim] サーバー設定を GlobalKeys へ配布した（{Providers.Count} 項目 / {payload.Length} 文字 → 16進 {hex.Length} 文字）。");

            // 🔴 自己検査: 配った値を、クライアントと同じ経路（GlobalKeyAdd が小文字化して空白で分けた結果）で読み戻す。
            //    サーバー自身への SetGlobalKey は同期で処理される（ZRoutedRpc.InvokeRoutedRPC が自分宛てなら HandleRoutedRPC を直接呼ぶ）。
            //    旧形式はここが 0 のまま気づかれなかった（[V-158]）。
            //    🔴 数だけでなく値も比べる。数だけだと、値の中の ';' で後ろが切れても OK になっていた（2026-10-30 の ModKnobs の2件目）。
            Dictionary<string, string> back = Current();
            int same = 0;
            for (int i = 0; i < sent.Count; i++)
            {
                string v;
                if (back.TryGetValue(sent[i].Key, out v) && v == sent[i].Value)
                    same++;
            }
            if (back.Count == Providers.Count && same == Providers.Count)
                Plugin.Log.LogInfo($"[Everheim] サーバー設定の読み戻し OK（{same}/{Providers.Count} 項目）。");
            else
                Plugin.Log.LogWarning($"[Everheim] 🔴 サーバー設定の読み戻しが合わない（名前 {back.Count}/{Providers.Count}・値 {same}/{Providers.Count} 項目）。クライアントに届かない恐れ");
        }

        // 🔴 payload は「名前:値」を ';' でつなぐ。値の中の ';' と '%' は逃がす（ModKnobs の Entries は ';' で項目を区切る）。
        private static string Escape(string v) => v.Replace("%", "%25").Replace(";", "%3B");
        private static string Unescape(string v) => v.Replace("%3B", ";").Replace("%25", "%");

        /// <summary>この mod が過去に書いた everheim_cfg 行を全部消す。</summary>
        private static void RemoveExisting(ZoneSystem zs)
        {
            if (zs.m_globalKeysValues != null && zs.m_globalKeysValues.ContainsKey(KeyName))
            {
                // Dictionary 側に載っている場合は key 名だけで消せる。
                zs.RemoveGlobalKey(KeyName);
            }

            // 旧形式（"everheim_cfg=..." が丸ごと名前になっていたもの）と、新形式の行を全部消す。
            // m_globalKeys の各行は小文字化済みなので、小文字の KeyName で前方一致を見ればよい。
            List<string> keys = zs.GetGlobalKeys();
            if (keys == null)
                return;

            for (int i = 0; i < keys.Count; i++)
            {
                if (keys[i] != null && keys[i].StartsWith(KeyName, StringComparison.Ordinal))
                    zs.RemoveGlobalKey(keys[i]);
            }
        }

        private static readonly Dictionary<string, string> Empty = new Dictionary<string, string>();

        /// <summary>サーバーの値が手元に届いているか（Everheim の入っていないサーバーに客として入ると false）。</summary>
        public static bool HasServerValues => Current().Count > 0;

        /// <summary>サーバーが配った payload を辞書として取り出す。無ければ空の辞書。</summary>
        private static Dictionary<string, string> Current()
        {
            ZoneSystem zs = ZoneSystem.instance;
            string raw = null;
            if (zs == null || zs.m_globalKeysValues == null
                || !zs.m_globalKeysValues.TryGetValue(KeyName, out raw) || string.IsNullOrEmpty(raw))
            {
                // 🔴 キーが無いなら空に戻す。前のワールド（別のサーバー）の値を持ち越さない（敵対レビュー B-5）。
                _cachedRaw = null;
                _cached = Empty;
                return _cached;
            }

            if (ReferenceEquals(raw, _cachedRaw))
                return _cached;
            // 🔴 中身が同じでも別の実体なら、ここで覚え直す（2026-11-19 作者「成果の導きで商人の位置を特定したらめっちゃ重くなる。抜けたら軽くなった」）。
            //    サーバーがグローバルキーを配り直す（導きの印・ボスの撃破・修飾子）と、端末は一覧を消して小文字化した新しい文字列で入れ直す。
            //    前は `raw == _cachedRaw` で中身を比べて返すだけだったので、覚えた方は古い実体のまま残り、設定を読むたびに
            //    16進 約2.9万文字を頭から比べ続けた（607 か所から毎フレーム呼ばれる）。入り直すと最初の読みで実体が揃うので軽くなっていた。
            if (raw == _cachedRaw)
            {
                _cachedRaw = raw;
                return _cached;
            }

            string text = FromHex(raw);
            if (text == null)
            {
                FirstN.Log("ServerConfig.badhex", 3, $"[Everheim] サーバー設定の形式が読めない（{raw.Length} 文字）。手元の値で動く");
                _cachedRaw = raw;
                _cached = Empty;
                return _cached;
            }

            var parsed = new Dictionary<string, string>();
            string[] parts = text.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                int sep = parts[i].IndexOf(':');
                if (sep <= 0)
                    continue;
                parsed[parts[i].Substring(0, sep)] = Unescape(parts[i].Substring(sep + 1));
            }

            _cachedRaw = raw;
            _cached = parsed;
            Plugin.Log.LogInfo($"[Everheim] サーバー設定を受け取った（{parsed.Count} 項目）。");
            return _cached;
        }

        /// <summary>サーバー値があればそれを、無ければローカル設定の値を返す。</summary>
        public static string GetString(string key, string local)
        {
            string v;
            return Current().TryGetValue(key, out v) ? v : local;
        }

        public static float GetFloat(string key, float local)
        {
            string v;
            float parsed;
            if (Current().TryGetValue(key, out v) &&
                float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
                return parsed;
            return local;
        }

        public static int GetInt(string key, int local)
        {
            string v;
            int parsed;
            if (Current().TryGetValue(key, out v) &&
                int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
                return parsed;
            return local;
        }

        private static string ToHex(string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes)
                sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        /// <summary>16進を戻す。16進でなければ null（旧形式の残骸など）。</summary>
        private static string FromHex(string hex)
        {
            if (hex.Length % 2 != 0)
                return null;
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                if (!byte.TryParse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes[i]))
                    return null;
            }
            try { return Encoding.UTF8.GetString(bytes); }
            catch { return null; }
        }

        /// <summary>ロケール非依存の数値表記。`,` を小数点にする環境で payload が壊れるのを防ぐ。</summary>
        public static string Num(float v)
        {
            return v.ToString("0.####", CultureInfo.InvariantCulture);
        }

        public static string Num(int v)
        {
            return v.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// サーバー設定を配るタイミング。**2箇所から呼ぶ**（どちらも冪等）。
    ///
    /// 🔴 1箇所では足りない理由:
    ///   `ZoneSystem.Start` は RPC を登録するだけで、**GlobalKeys のロードはしていない**
    ///   （`ZoneSystem.Load(BinaryReader, World)` が別にある）。
    ///   Start だけで書くと、後からセーブ由来の globalkeys に**上書きされて消える**恐れがある。
    ///   そこで **`ZoneSystem.Load` の後にもう一度書く**。
    ///   Load はサーバーでしか呼ばれないが、`PublishIfServer` がどちらにせよサーバー判定をする。
    ///
    /// 書くたびに古い `everheim_cfg` 行を消してから書くので、何度呼ばれても増えない。
    /// </summary>
    [HarmonyPatch(typeof(ZoneSystem), "Start")]
    public static class ZoneSystem_Start_PublishConfig
    {
        private static void Postfix()
        {
            ServerConfigPublisher.Run("ZoneSystem.Start");
        }
    }

    /// <summary>セーブから globalkeys を読み込んだ後。ここが本命。</summary>
    [HarmonyPatch(typeof(ZoneSystem), nameof(ZoneSystem.Load))]
    public static class ZoneSystem_Load_PublishConfig
    {
        private static void Postfix()
        {
            ServerConfigPublisher.Run("ZoneSystem.Load");
        }
    }

    /// <summary>
    /// サーバーで evar.everheim.cfg が保存されたら、読み直して配り直す（受け入れ条件5・2026-11-14）。
    /// 入り直し無しで全員に効く（GlobalKeys の書き換えはバニラが接続中の全員へ送る）。
    /// 🔴 効くのは、値を使うときに ServerConfig.Get… で読み直すモジュールだけ。ワールドに入ったときに1回だけ読むモジュールは入り直しで効く。
    /// </summary>
    [HarmonyPatch(typeof(ZNet), "Update")]
    public static class ServerConfigWatch
    {
        private static float _next;
        private static DateTime _stamp;

        private static void Postfix(ZNet __instance)
        {
            if (UnityEngine.Time.realtimeSinceStartup < _next || !__instance.IsServer() || Plugin.Cfg == null) return;
            _next = UnityEngine.Time.realtimeSinceStartup + 2f;
            try
            {
                DateTime st = System.IO.File.GetLastWriteTimeUtc(Plugin.Cfg.ConfigFilePath);
                if (_stamp == default) { _stamp = st; return; }
                if (st == _stamp) return;
                _stamp = st;
                Plugin.Cfg.Reload();
                Plugin.Log.LogInfo("[Everheim] サーバーの設定ファイルが保存されたので読み直した");
                ServerConfigPublisher.Run("設定ファイルの保存");
                _stamp = System.IO.File.GetLastWriteTimeUtc(Plugin.Cfg.ConfigFilePath);   // 読み直しで書き戻されても、もう一度は走らない
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Everheim] 設定ファイルを読み直せなかった: " + e.Message);
            }
        }
    }

    internal static class ServerConfigPublisher
    {
        public static void Run(string origin)
        {
            try
            {
                ServerConfig.PublishIfServer();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Everheim] サーバー設定の配布に失敗した（{origin}）: {e}");
            }
        }
    }
}
