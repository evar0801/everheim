using System;
using BepInEx.Configuration;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 海の上で死んだら、船の上で生き返る（節 `113_RespawnChoice` の「最後に死んだ周辺」の続き・2026-11-21）。
    ///
    /// 作者の言葉:「海の上で死んだとき、可能な限り船の上で生き返るようにしよう。船が壊されていたら、近くにいかだを作成してそのうえで起こさせよう。」
    ///
    /// ── 今までの形 ──
    ///   「最後に死んだ周辺」は、死んだ場所の周り 300m（SearchMax）の陸を探す。海の真ん中では陸が無く、ベッド（無ければ犠牲の石）へ戻していた。
    ///
    /// ── ここでやること（本人の端末だけ）──
    ///   ① 死んだ瞬間に「海の上か」を決める: 乗っている船がある（Ship.GetLocalShip）・泳いでいる・水の中・足元の地面が海面より 2m 以上下。
    ///      船は、乗っている船か、40m 以内でいちばん近い船の ZDOID を控える。
    ///   ② 「最後に死んだ周辺」で生き返るとき、陸を探す代わりに、控えた船の周りを読み込んで待ち、船の甲板の上に立たせる。
    ///      船が見つからない（壊れた・沈んだ）ときは、死んだ場所の海面に筏（Raft）を作り、その上に立たせる。
    ///   甲板の高さは、船の当たり判定を真上から下へ当てて一番高い所を取る（船の種類ごとの数字を持たない）。
    /// </summary>
    internal static class SeaRespawnConfig
    {
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> ShipSearch;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(RespawnChoiceConfig.Section, "SeaRespawnOnShip", true,
                "true で、海の上で死んで「最後に死んだ周辺」を選んだとき、船の上で生き返る（船が無ければ死んだ場所に筏を作ってその上）。サーバーの値が全員に配られる。");
            ShipSearch = config.Bind(RespawnChoiceConfig.Section, "SeaShipSearch", 40f,
                new ConfigDescription("泳いでいて船に乗っていないとき、何 m 以内の船を「自分の船」とみなすか。", new AcceptableValueRange<float>(5f, 200f)));
            ServerConfig.Register("rspSea", () => Enabled.Value ? "1" : "0");
        }

        public static bool IsOn() => ServerConfig.GetString("rspSea", Enabled != null && Enabled.Value ? "1" : "0") == "1";
    }

    internal static class SeaRespawn
    {
        private const string Tag = "[RespawnChoice/海]";

        internal static bool AtSea;
        private static ZDOID _ship;
        private static Vector3 _deathPos;
        private static bool _rafted;
        private static float _wait;

        internal static void Reset()
        {
            AtSea = false;
            _ship = ZDOID.None;
            _rafted = false;
            _wait = 0f;
        }

        /// <summary>死んだ瞬間に呼ぶ。海の上なら船を控える。</summary>
        internal static void OnDeath(Player p)
        {
            Reset();
            if (p == null || !SeaRespawnConfig.IsOn()) return;
            Vector3 pos = p.transform.position;
            float water = ZoneSystem.instance != null ? ZoneSystem.instance.m_waterLevel : 30f;
            Ship ship = Ship.GetLocalShip();
            bool deep = WorldGenerator.instance != null && WorldGenerator.instance.GetHeight(pos.x, pos.z) < water - 2f;
            bool wet = p.IsSwimming() || p.InWater();
            if (ship == null && !(deep && (wet || pos.y < water + 6f))) return;
            if (pos.y > 4000f) return;   // ダンジョンの中
            if (ship == null) ship = Nearest(pos, SeaRespawnConfig.ShipSearch != null ? SeaRespawnConfig.ShipSearch.Value : 40f);
            AtSea = true;
            _deathPos = pos;
            ZNetView nv = ship != null ? ship.GetComponent<ZNetView>() : null;
            if (nv != null && nv.IsValid()) _ship = nv.GetZDO().m_uid;
            Plugin.Log.LogInfo($"{Tag} 海の上で死んだ ({pos.x:0},{pos.z:0})。船: {(ship != null ? Utils.GetPrefabName(ship.gameObject) : "なし")}");
        }

        private static Ship Nearest(Vector3 pos, float range)
        {
            Ship best = null;
            float bd = range * range;
            foreach (IMonoUpdater u in Ship.Instances)
            {
                Ship s = u as Ship;
                if (s == null) continue;
                float d = (s.transform.position - pos).sqrMagnitude;
                if (d < bd) { bd = d; best = s; }
            }
            return best;
        }

        /// <summary>
        /// 「最後に死んだ周辺」の代わりに呼ぶ。true を返したら point に立たせる。false の間は待つ。
        /// give は、どうしても立てない（時間切れ）ときに true になる（呼び出し側が陸探しに戻す）。
        /// </summary>
        internal static bool Find(float dt, float loadDuration, out Vector3 point, out bool give)
        {
            point = Vector3.zero;
            give = false;
            ZDO zdo = !_ship.IsNone() && ZDOMan.instance != null ? ZDOMan.instance.GetZDO(_ship) : null;
            Vector3 target = zdo != null ? zdo.GetPosition() : _deathPos;
            float water = ZoneSystem.instance != null ? ZoneSystem.instance.m_waterLevel : 30f;
            if (zdo == null) target.y = water;
            ZNet.instance.SetReferencePosition(target);
            _wait += dt;
            if (_wait > 30f) { give = true; Plugin.Log.LogWarning($"{Tag} 30秒たっても船の周りが読み込めない。陸を探す"); return false; }
            if (_wait < loadDuration || !ZNetScene.instance.IsAreaReady(target)) return false;

            ZNetView found = zdo != null ? ZNetScene.instance.FindInstance(zdo) : null;
            GameObject ship = found != null ? found.gameObject : null;
            if (ship == null && !_rafted)
            {
                GameObject prefab = ZNetScene.instance.GetPrefab("Raft");
                if (prefab == null) { give = true; Plugin.Log.LogWarning($"{Tag} 筏の prefab が無い。陸を探す"); return false; }
                Vector3 at = new Vector3(_deathPos.x, water, _deathPos.z);
                ship = UnityEngine.Object.Instantiate(prefab, at, Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f));
                _rafted = true;
                ZNetView nv = ship.GetComponent<ZNetView>();
                if (nv != null && nv.IsValid()) _ship = nv.GetZDO().m_uid;
                Plugin.Log.LogInfo($"{Tag} 船が見つからないので、死んだ場所に筏を作った ({at.x:0},{at.z:0})");
                return false;   // 次の回で甲板を取る（当たり判定が落ち着いてから）
            }
            if (ship == null) return false;
            point = Deck(ship);
            Plugin.Log.LogInfo($"{Tag} {(_rafted ? "筏" : "船")}の上で生き返る ({point.x:0},{point.y:0.0},{point.z:0})");
            return true;
        }

        /// <summary>船の当たり判定を真上から当てて、真ん中あたりで一番高い面の少し上を返す。</summary>
        private static Vector3 Deck(GameObject ship)
        {
            Vector3 c = ship.transform.position;
            float top = float.NegativeInfinity;
            Vector3 best = c + Vector3.up * 1.5f;
            foreach (Collider col in ship.GetComponentsInChildren<Collider>())
            {
                if (col == null || !col.enabled || col.isTrigger) continue;
                var ray = new Ray(new Vector3(c.x, c.y + 20f, c.z), Vector3.down);
                if (col.Raycast(ray, out RaycastHit hit, 40f) && hit.point.y > top && hit.point.y < c.y + 6f)
                {
                    top = hit.point.y;
                    best = hit.point;
                }
            }
            best.y += 0.3f;
            return best;
        }
    }
}
