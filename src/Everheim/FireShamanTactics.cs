using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 火のシャーマンを、体力を盛らずに強くする4つ（2026-11-21）。
    ///
    /// 友人C「グレイドワーフメイジは強い魔物にしたいなら今のままだとマジで雑魚」を受けて、作者が選んだ4案:
    ///   作者の言葉:「怯みにくくする (推奨),近づかれたら跳び退く,火の玉で燃える床を残す,ブルートが割って入る」
    ///   作者の言葉:「バッグステップは何回も出ないように、クールタイムを5秒にしよう。」
    ///
    /// ① 怯みにくくする: 技を撃っている間（攻撃の状態・炎のブレスを吐いている間）だけ、殴られてもよろめかない
    ///    （Character.AddStaggerDamage を止める。盾で弾かれた・パリィされたときのよろめきは別の道なので残る）。
    /// ② 近づかれたら跳び退く: DodgeReach より近くから殴られたら、部品 Backstep で殴った相手から離れる向きへ跳び、
    ///    着地したら火の玉を撃つ（間隔を無視）。1体につき DodgeCooldown（5）秒に1回まで。
    /// ③ 燃える床: 火の玉が当たった所に、FloorSeconds 秒燃える床を残す（火のダメージ・仲間は焼かない）。
    /// ④ ブルートが割って入る: 一緒に湧いたブルート（Escort・ZDO にシャーマンの印）は、シャーマンの GuardRadius 以内に
    ///    入った相手（既定はプレイヤーだけ）を優先して狙う。
    ///
    /// 走るのは生き物の持ち主の機械。値はサーバーの cfg に揃える（床の形だけは起動時に作るので、その端末の cfg）。
    /// </summary>
    internal static class FireShamanTacticsConfig
    {
        public const string Section = FireShamanConfig.Section;

        public static ConfigEntry<bool> CastArmor;
        public static ConfigEntry<bool> Dodge;
        public static ConfigEntry<float> DodgeReach, DodgeCooldown, DodgeChance;
        public static ConfigEntry<bool> DodgeFireball;
        public static ConfigEntry<bool> Floor;
        public static ConfigEntry<float> FloorSeconds, FloorRadius, FloorDamage;
        public static ConfigEntry<string> FloorSource;
        public static ConfigEntry<bool> Guard, GuardPlayersOnly;
        public static ConfigEntry<float> GuardRadius;
        public static ConfigEntry<float> ProbeHitEvery;

        public static void Bind(ConfigFile c)
        {
            CastArmor = c.Bind(Section, "CastArmor", true, "技を撃っている間（ブレスを吐いている間も）は、殴られてもよろめかない（2026-11-21 作者「怯みにくくする」）。");
            Dodge = c.Bind(Section, "Dodge", true, "近くから殴られたら跳び退き（部品 Backstep・280_Backstep の距離と時間）、着地したら火の玉を撃つ（2026-11-21 作者「近づかれたら跳び退く」）。");
            DodgeReach = c.Bind(Section, "DodgeReach", 4f, new ConfigDescription("殴った相手がこれより近いと跳び退く（m）。", new AcceptableValueRange<float>(1f, 10f)));
            DodgeCooldown = c.Bind(Section, "DodgeCooldown", 5f, new ConfigDescription("跳び退いてから次に跳べるまでの秒数（1体ごと。2026-11-21 作者「クールタイムを5秒にしよう」）。", new AcceptableValueRange<float>(0.5f, 60f)));
            DodgeChance = c.Bind(Section, "DodgeChance", 1f, new ConfigDescription("跳べるときに殴られて跳ぶ割合。", new AcceptableValueRange<float>(0f, 1f)));
            DodgeFireball = c.Bind(Section, "DodgeFireball", true, "跳び退いて着地したら、火の玉を撃つ（間隔を無視）。");
            Floor = c.Bind(Section, "Floor", true, "火の玉が当たった所に燃える床を残す（2026-11-21 作者「火の玉で燃える床を残す」）。");
            FloorSeconds = c.Bind(Section, "FloorSeconds", 4f, new ConfigDescription("燃える床が残る秒数（起動時に作る）。", new AcceptableValueRange<float>(1f, 15f)));
            FloorRadius = c.Bind(Section, "FloorRadius", 2.5f, new ConfigDescription("燃える床の半径（m・起動時に作る）。", new AcceptableValueRange<float>(0.5f, 6f)));
            FloorDamage = c.Bind(Section, "FloorDamage", 5f, new ConfigDescription("燃える床の火のダメージ（0.5 秒ごと。5 で 1秒 10・立ち続けると燃える）。起動時に作る。", new AcceptableValueRange<float>(0f, 100f)));
            FloorSource = c.Bind(Section, "FloorSource", "charred_fireball_aoe,DvergerStaffFire_fire_aoe", "燃える床の元にする prefab（Aoe と ZNetView を持つもの・カンマ区切りで先に見る）。既定はバニラの灰の地の火の魔道士の火の玉が残す火。どれも無ければ、火のダメージの Aoe で一番長く残るものを自動で選ぶ（mod の aspect_ は除く）。");
            Guard = c.Bind(Section, "Guard", true, "一緒に湧いたブルートが、シャーマンに近づいた相手を優先して狙う（2026-11-21 作者「ブルートが割って入る」）。");
            GuardRadius = c.Bind(Section, "GuardRadius", 6f, new ConfigDescription("シャーマンからこの距離（m）に入った相手を、ブルートが狙う。", new AcceptableValueRange<float>(1f, 20f)));
            GuardPlayersOnly = c.Bind(Section, "GuardPlayersOnly", true, "割って入るのはプレイヤーが近づいたときだけ（false なら飼いならした生き物にも）。");
            ProbeHitEvery = c.Bind(Section, "ProbeHitEvery", 0f, new ConfigDescription("検証用: 戦闘の検査（CombatProbe）の的から、この秒数ごとに火のシャーマンを殴る（よろめきと跳び退きを確かめる）。0 で殴らない。本番では 0 のまま。", new AcceptableValueRange<float>(0f, 10f)));

            ServerConfig.Register("fsArm", () => CastArmor.Value ? "1" : "0");
            ServerConfig.Register("fsDod", () => Dodge.Value ? "1" : "0");
            ServerConfig.Register("fsDodR", () => ServerConfig.Num(DodgeReach.Value));
            ServerConfig.Register("fsDodC", () => ServerConfig.Num(DodgeCooldown.Value));
            ServerConfig.Register("fsDodP", () => ServerConfig.Num(DodgeChance.Value));
            ServerConfig.Register("fsDodF", () => DodgeFireball.Value ? "1" : "0");
            ServerConfig.Register("fsFlr", () => Floor.Value ? "1" : "0");
            ServerConfig.Register("fsGrd", () => Guard.Value ? "1" : "0");
            ServerConfig.Register("fsGrdR", () => ServerConfig.Num(GuardRadius.Value));
            ServerConfig.Register("fsGrdP", () => GuardPlayersOnly.Value ? "1" : "0");
            FireShamanMoreConfig.Bind(c);
        }

        public static bool B(string key, ConfigEntry<bool> e) => ServerConfig.GetInt(key, e.Value ? 1 : 0) == 1;
        public static float F(string key, ConfigEntry<float> e) => ServerConfig.GetFloat(key, e.Value);
    }

    internal static partial class FireShamanTactics
    {
        private const string Tag = FireShaman.Tag;
        private const string GuardKey = "ev_fs_guard";
        internal const string FloorName = "Everheim_GreydwarfMage_FireFloor";

        private static readonly AccessTools.FieldRef<Character, ZNetView> _nview = AccessTools.FieldRefAccess<Character, ZNetView>("m_nview");
        private static readonly AccessTools.FieldRef<Humanoid, float> _sinceAttack = AccessTools.FieldRefAccess<Humanoid, float>("m_timeSinceLastAttack");

        private static bool Owner(Character c)
        {
            ZNetView nv = c != null ? _nview(c) : null;
            return nv != null && nv.IsValid() && nv.IsOwner();
        }

        // ---------------------------------------------------------------- ① 技の最中はよろめかない

        internal static bool BlockStagger(Character c)
        {
            if (!FireShamanConfig.On() || !FireShamanTacticsConfig.B("fsArm", FireShamanTacticsConfig.CastArmor)) return false;
            Humanoid h = c as Humanoid;
            if (h == null || !FireShaman.IsMage(h) || h.IsDead()) return false;
            return FireShaman.Casting(h);
        }

        // ---------------------------------------------------------------- ② 殴られたら跳び退く → 火の玉

        private static readonly Dictionary<Character, float> _dodgeReady = new Dictionary<Character, float>();
        private static readonly Dictionary<Character, float> _lastDodge = new Dictionary<Character, float>();
        private sealed class Jump { public float At; public Character Foe; }
        private static readonly Dictionary<Humanoid, Jump> _jumps = new Dictionary<Humanoid, Jump>();

        internal static void OnDamaged(Character c, HitData hit)
        {
            if (!FireShamanConfig.On() || !FireShamanTacticsConfig.B("fsDod", FireShamanTacticsConfig.Dodge)) return;
            Humanoid h = c as Humanoid;
            if (h == null || hit == null || !FireShaman.IsMage(h) || h.IsDead() || !Owner(h)) return;
            Character foe = hit.GetAttacker();
            if (foe == null || foe == h) return;
            Vector3 d = h.transform.position - foe.transform.position;
            d.y = 0f;
            if (d.magnitude > FireShamanTacticsConfig.F("fsDodR", FireShamanTacticsConfig.DodgeReach)) return;
            if (FireShaman.Casting(h) || Backstep.Active(h)) return;   // 技の最中は撃ち切る（①）
            if (FireShamanThird.TryNovaOnHit(h, d.magnitude))
            {
                FirstN.Log("fs_dodge_nova", 20, Tag + $"殴られたが全周の技が撃てるので、跳び退かずに全周の技（相手 {d.magnitude:0.0}m）");
                return;
            }
            float ready;
            if (_dodgeReady.TryGetValue(h, out ready) && Time.time < ready)
            {
                FirstN.Log("fs_dodge_cd", 12, Tag + $"殴られたが跳び退きは待ち（あと {ready - Time.time:0.0}s）");
                return;
            }
            if (UnityEngine.Random.value > FireShamanTacticsConfig.F("fsDodP", FireShamanTacticsConfig.DodgeChance)) return;
            if (!Backstep.AwayFrom(h, foe.transform.position, -1f, -1f, null, "火のシャーマン・殴られた")) return;
            if (_dodgeReady.Count > 64) { _dodgeReady.Clear(); _lastDodge.Clear(); }
            float cd = FireShamanTacticsConfig.F("fsDodC", FireShamanTacticsConfig.DodgeCooldown);
            float last;
            string gap = _lastDodge.TryGetValue(h, out last) ? $"前の跳び退きから {Time.time - last:0.0}s" : "初めて";
            _dodgeReady[h] = Time.time + cd;
            _lastDodge[h] = Time.time;
            if (FireShamanTacticsConfig.B("fsDodF", FireShamanTacticsConfig.DodgeFireball))
            {
                if (_jumps.Count > 64) _jumps.Clear();
                _jumps[h] = new Jump { At = Time.time, Foe = foe };
            }
            FirstN.Log("fs_dodge", 30, Tag + $"殴られたので跳び退く（相手 {d.magnitude:0.0}m・{gap}・次は {cd:0.#}s 後から）");
        }

        /// <summary>跳び退きの後、着地したら火の玉を撃つ。処理したコマは true（ほかの動きをしない）。</summary>
        internal static bool AfterJump(MonsterAI ai, Humanoid h)
        {
            Jump j;
            if (!_jumps.TryGetValue(h, out j)) return false;
            if (Backstep.Active(h)) return true;
            if (h.IsDead() || Time.time - j.At > 3f) { _jumps.Remove(h); FirstN.Log("fs_dodge_end", 10, Tag + "跳び退きの後の火の玉をやめた（時間切れ）"); return false; }
            if (h.InAttack() || h.IsStaggering()) return true;
            Character tgt = j.Foe != null && !j.Foe.IsDead() ? j.Foe : ai.GetTargetCreature();
            if (tgt == null) { _jumps.Remove(h); return false; }
            ItemDrop.ItemData it = FireShaman.EquipByName(h, FireShaman.FireballName);
            if (it == null) { _jumps.Remove(h); return false; }
            _sinceAttack(h) = 100f;
            Vector3 d = tgt.transform.position - h.transform.position;
            d.y = 0f;
            if (d.sqrMagnitude > 0.01f) h.transform.rotation = Quaternion.LookRotation(d.normalized);
            bool ok = h.StartAttack(tgt, false);
            if (!ok) return true;   // 次のコマでもう一度
            _jumps.Remove(h);
            FirstN.Log("fs_dodge_fire", 30, Tag + $"跳び退いて {Time.time - j.At:0.00}s で火の玉を撃った（相手まで {d.magnitude:0.0}m）");
            return true;
        }

        // ---------------------------------------------------------------- ③ 燃える床

        private static GameObject _floor, _floorSrc;

        /// <summary>火の Aoe を写して、半径・秒・火のダメージ（0.5 秒ごと）を入れ、仲間を焼かない形にする。</summary>
        internal static GameObject CloneAoe(GameObject src, string name, float r, float sec, float fire, out float r0)
        {
            GameObject g = BossFights.Clone(src, name);
            Aoe first = g.GetComponentInChildren<Aoe>(true);
            r0 = first != null && first.m_radius > 0.05f ? first.m_radius : r;
            bool wasFire = first != null && first.m_damage.m_fire > 0f;
            foreach (Aoe a in g.GetComponentsInChildren<Aoe>(true))
            {
                a.m_attachToCaster = false;
                a.m_useAttackSettings = false;
                a.m_radius = r;
                a.m_ttl = sec;
                a.m_hitInterval = 0.5f;
                a.m_damage = new HitData.DamageTypes { m_fire = fire };
                a.m_hitOwner = false;
                a.m_hitSame = false;
                a.m_hitFriendly = false;
                a.m_hitEnemy = true;
                a.m_hitCharacters = true;
                a.m_hitProps = false;
            }
            float k = Mathf.Clamp(r / r0, 0.3f, 4f);
            if (Mathf.Abs(k - 1f) > 0.05f) g.transform.localScale = g.transform.localScale * k;
            foreach (TimedDestruction t in g.GetComponentsInChildren<TimedDestruction>(true)) t.m_timeout = sec + 1f;
            if (!wasFire || (FireShamanLookConfig.ImpactNoGreen.Value && FireShamanLook.HasGreen(g))) FireShaman.PaintFire(g, 0f);
            return g;
        }

        internal static string MakeFloor(ZNetScene scene)
        {
            if (!FireShamanTacticsConfig.Floor.Value) return null;
            if (_floor == null)
            {
                GameObject src = null;
                string how = "名指し";
                foreach (string raw in (FireShamanTacticsConfig.FloorSource.Value ?? "").Split(','))
                {
                    string n = raw.Trim();
                    if (n.Length == 0) continue;
                    GameObject p = scene.GetPrefab(n);
                    if (p != null && p.GetComponentInChildren<Aoe>(true) != null && p.GetComponent<ZNetView>() != null) { src = p; break; }
                }
                var cands = new List<string>();
                if (src == null)
                {
                    how = "自動";
                    float best = -1f;
                    foreach (GameObject p in scene.m_prefabs ?? new List<GameObject>())
                    {
                        if (p == null || p.GetComponent<ZNetView>() == null) continue;
                        Aoe a = p.GetComponentInChildren<Aoe>(true);
                        if (a == null || a.m_damage.m_fire <= 0f || p.GetComponentInChildren<ParticleSystem>(true) == null) continue;
                        if (p.GetComponent<Character>() != null || p.GetComponent<Projectile>() != null || p.name.StartsWith("aspect_")) continue;
                        cands.Add($"{p.name}(ttl{a.m_ttl:0.#}/r{a.m_radius:0.#}/火{a.m_damage.m_fire:0.#}{(a.m_attachToCaster ? "/付く" : "")})");
                        float score = a.m_ttl + (a.m_attachToCaster ? -100f : 0f);
                        if (score > best) { best = score; src = p; }
                    }
                }
                if (src == null)
                {
                    how = "毒の吐きの煙を炎の色に";
                    src = scene.GetPrefab("shaman_attack_aoe");
                }
                if (src == null) { Plugin.Log.LogWarning(Tag + "燃える床の元が見つからない（火の Aoe も shaman_attack_aoe も無い）。"); return "燃える床: 元が無いので作らない"; }
                if (cands.Count > 0) Plugin.Log.LogInfo(Tag + "燃える床の候補: " + string.Join(" ", cands.Count > 20 ? cands.GetRange(0, 20).ToArray() : cands.ToArray()));

                _floorSrc = src;
                _floor = CloneAoe(src, FloorName, FireShamanTacticsConfig.FloorRadius.Value, FireShamanTacticsConfig.FloorSeconds.Value, FireShamanTacticsConfig.FloorDamage.Value, out float r0);
                Plugin.Log.LogInfo(Tag + $"燃える床の元: {src.name}（{how}・元の半径 {r0:0.#}m）");
            }
            FireShaman.Register(scene, _floor);
            Aoe f = _floor.GetComponentInChildren<Aoe>(true);
            return $"燃える床（{FloorName}・半径 {f.m_radius:0.#}m・{f.m_ttl:0.#}秒・火 {f.m_damage.m_fire:0.#}/0.5秒）";
        }

        private static readonly AccessTools.FieldRef<Projectile, Character> _prOwner = AccessTools.FieldRefAccess<Projectile, Character>("m_owner");
        private static readonly AccessTools.FieldRef<Projectile, ItemDrop.ItemData> _prWeapon = AccessTools.FieldRefAccess<Projectile, ItemDrop.ItemData>("m_weapon");

        internal static void OnProjectileHit(Projectile p, Vector3 hitPoint, bool water)
        {
            if (p == null) return;
            foreach (Shot s in _shots)
                if (s.Go == p.gameObject) { s.Last = water ? new Vector3(float.NaN, 0f, 0f) : hitPoint; FirstN.Log("fs_floor_seen", 6, Tag + $"火のシャーマンの弾が当たった（{(water ? "水" : "地面か体")}）"); }
        }

        private static void SpawnFloor(Humanoid h, Vector3 hitPoint, string why)
        {
            if (_floor == null || float.IsNaN(hitPoint.x) || !Owner(h)) return;
            Vector3 pos = hitPoint;
            float ground;
            if (ZoneSystem.instance != null && ZoneSystem.instance.GetSolidHeight(hitPoint + Vector3.up * 0.5f, out ground, 1000)
                && hitPoint.y - ground < 3f && hitPoint.y - ground > -1f)
                pos.y = ground;
            GameObject go = UnityEngine.Object.Instantiate(_floor, pos, Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f));
            var hit = new HitData();
            hit.m_damage.m_fire = FireShamanTacticsConfig.FloorDamage.Value;
            hit.SetAttacker(h);
            IProjectile ip = go.GetComponent<IProjectile>();
            if (ip != null) ip.Setup(h, Vector3.zero, 0f, hit, null, null);
            FirstN.Log("fs_floor", 30, Tag + $"{why}に燃える床を出した（シャーマンから {Vector3.Distance(pos, h.transform.position):0.0}m）");
        }

        /// <summary>火のシャーマンが撃った弾（作られた時点で覚え、消えた所に床を出す。当たり・寿命切れのどちらで終わっても出る）。</summary>
        private sealed class Shot { public GameObject Go; public Vector3 Last; public Humanoid Owner; public float T0; }
        private static readonly List<Shot> _shots = new List<Shot>();

        internal static void OnProjectileSetup(MonoBehaviour p, Character owner, ItemDrop.ItemData w)
        {
            if (_floor == null || p == null || !FireShamanConfig.On() || !FireShamanTacticsConfig.B("fsFlr", FireShamanTacticsConfig.Floor)) return;
            Humanoid h = owner as Humanoid;
            if (h == null || !FireShaman.IsMage(h)) return;
            string wn = w != null ? FireShaman.NameOf(h, w) : "(なし)";
            FirstN.Log("fs_shot", 6, Tag + $"火のシャーマンの弾を覚えた: 弾 {p.gameObject.name}（{p.GetType().Name}）・技 {wn}");
            if (w != null && wn != FireShaman.FireballName) return;
            if (_shots.Count > 64) _shots.RemoveAt(0);
            _shots.Add(new Shot { Go = p.gameObject, Last = p.transform.position, Owner = h, T0 = Time.time });
        }

        /// <summary>毎コマ（火のシャーマンの持ち主の処理から）: 覚えた弾の位置を控え、消えていたら最後の位置に床を出す。</summary>
        internal static void TrackShots()
        {
            for (int i = _shots.Count - 1; i >= 0; i--)
            {
                Shot s = _shots[i];
                if (s.Go != null && Time.time - s.T0 < 15f) { s.Last = s.Go.transform.position; continue; }
                _shots.RemoveAt(i);
                if (s.Go == null && s.Owner != null) SpawnFloor(s.Owner, s.Last, "弾が消えた所");
            }
        }

        /// <summary>燃える床で焼けた（Aoe が持ち主の印を付けた当たりを数える・検証の目印）。</summary>
        internal static void OnFloorBurn(Character victim, HitData hit)
        {
            if (victim == null || hit == null || hit.m_damage.m_fire <= 0f) return;
            Character a = hit.GetAttacker();
            if (a == null || !FireShaman.IsMage(a)) return;
            if (Mathf.Abs(hit.m_damage.m_fire - FireShamanTacticsConfig.FloorDamage.Value) > 0.01f) return;
            FirstN.Log("fs_floor_burn", 20, Tag + $"燃える床で {victim.name} が焼けた（火 {hit.m_damage.m_fire:0.#}）");
        }

        // ---------------------------------------------------------------- ④ ブルートが割って入る

        internal static void MarkGuard(GameObject escort, Humanoid shaman)
        {
            ZNetView nv = escort != null ? escort.GetComponent<ZNetView>() : null;
            ZDO z = nv != null && nv.IsValid() ? nv.GetZDO() : null;
            if (z != null && shaman != null) z.Set(GuardKey, shaman.GetZDOID());
        }

        private static readonly Dictionary<Humanoid, float> _guardNext = new Dictionary<Humanoid, float>();
        private static readonly List<Character> _near = new List<Character>();
        private static readonly System.Reflection.MethodInfo SetTargetM = AccessTools.Method(typeof(MonsterAI), "SetTarget", new[] { typeof(Character) });
        private static readonly System.Reflection.MethodInfo SetAlertedM = AccessTools.Method(typeof(BaseAI), "SetAlerted", new[] { typeof(bool) });

        internal static void Guard(MonsterAI ai, Humanoid h)
        {
            if (!FireShamanConfig.On() || !FireShamanTacticsConfig.B("fsGrd", FireShamanTacticsConfig.Guard) || SetTargetM == null) return;
            float next;
            if (_guardNext.TryGetValue(h, out next) && Time.time < next) return;
            if (_guardNext.Count > 512) _guardNext.Clear();
            _guardNext[h] = Time.time + 0.5f;
            if (h.IsDead() || h.IsTamed() || !Owner(h)) return;
            ZDOID id = _nview(h).GetZDO().GetZDOID(GuardKey);
            if (id == ZDOID.None || ZNetScene.instance == null) return;
            GameObject sg = ZNetScene.instance.FindInstance(id);
            Character sh = sg != null ? sg.GetComponent<Character>() : null;
            if (sh == null || sh.IsDead()) return;
            float r = FireShamanTacticsConfig.F("fsGrdR", FireShamanTacticsConfig.GuardRadius);
            bool playersOnly = FireShamanTacticsConfig.B("fsGrdP", FireShamanTacticsConfig.GuardPlayersOnly);
            _near.Clear();
            Character.GetCharactersInRange(sh.transform.position, r, _near);
            Character best = null;
            float bestD = float.MaxValue;
            foreach (Character c in _near)
            {
                if (c == null || c == h || c == sh || c.IsDead() || (playersOnly && !c.IsPlayer()) || !BaseAI.IsEnemy(h, c)) continue;
                float d = Vector3.Distance(c.transform.position, sh.transform.position);
                if (d < bestD) { bestD = d; best = c; }
            }
            if (best == null) return;
            Character cur = ai.GetTargetCreature();
            if (cur == best) { FirstN.Log("fs_guard_same", 3, Tag + $"ブルートが割って入る: {best.name}（シャーマンから {bestD:0.0}m）を既に狙っている"); return; }
            SetTargetM.Invoke(ai, new object[] { best });
            if (!ai.IsAlerted() && SetAlertedM != null) SetAlertedM.Invoke(ai, new object[] { true });
            FirstN.Log("fs_guard", 30, Tag + $"ブルートが割って入る: {best.name}（シャーマンから {bestD:0.0}m）を狙う（前の相手: {(cur != null ? cur.name : "なし")}）");
        }

        // ---------------------------------------------------------------- 検証用: 的から殴る

        private static float _probeNext;

        /// <summary>戦闘の検査の的から、ProbeHitEvery 秒ごとにシャーマンを殴る（シャーマンの持ち主の毎コマから呼ぶ）。</summary>
        internal static void ProbeTick(Humanoid mage)
        {
            float every = FireShamanTacticsConfig.ProbeHitEvery != null ? FireShamanTacticsConfig.ProbeHitEvery.Value : 0f;
            if (every <= 0f || Time.time < _probeNext || mage == null || mage != CombatProbe.Boss) return;
            Character foe = CombatProbe.Target;
            if (foe == null || foe.IsDead() || mage.IsDead() || !Owner(mage)) return;
            _probeNext = Time.time + every;
            var hit = new HitData();
            hit.m_damage.m_blunt = 5f;
            hit.m_staggerMultiplier = 1000f;
            hit.m_point = mage.GetCenterPoint();
            Vector3 dir = mage.transform.position - foe.transform.position;
            dir.y = 0f;
            float dist = dir.magnitude;
            hit.m_dir = dir.sqrMagnitude > 0.01f ? dir.normalized : mage.transform.forward;
            hit.SetAttacker(foe);
            FirstN.Log("fs_probe_hit", 80, Tag + $"検証: 的から殴る（{dist:0.0}m・{(FireShaman.Casting(mage) ? "技の最中" : "技の外")}）");
            mage.Damage(hit);
        }
    }

    [HarmonyPatch(typeof(Character), "AddStaggerDamage")]
    public static class Character_AddStaggerDamage_FireShaman
    {
        [ThreadStatic] private static bool _blocked;

        private static bool Prefix(Character __instance, ref bool __result)
        {
            _blocked = false;
            try
            {
                if (!FireShamanTactics.BlockStagger(__instance)) return true;
                _blocked = true;
                __result = false;
                FirstN.Log("fs_armor", 30, FireShaman.Tag + "技の最中なのでよろめかない");
                return false;
            }
            catch (Exception e) { FirstN.Log("fs_armor_err", 3, FireShaman.Tag + "よろめきの門で例外: " + e.Message); return true; }
        }

        private static void Postfix(Character __instance, bool __result)
        {
            if (_blocked || !__result) return;
            try { if (FireShaman.IsMage(__instance)) FirstN.Log("fs_stagger", 30, FireShaman.Tag + "よろめいた（技の外）"); }
            catch { }
        }
    }

    /// <summary>🔴 持ち主の端末で走る `RPC_Damage` の後（Backstep と同じ）。</summary>
    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    public static class Character_RPC_Damage_FireShaman
    {
        private static void Postfix(Character __instance, HitData hit)
        {
            try { FireShamanTactics.OnDamaged(__instance, hit); FireShamanTactics.OnFloorBurn(__instance, hit); }
            catch (Exception e) { FirstN.Log("fs_dodge_err", 3, FireShaman.Tag + "跳び退きで例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Projectile), nameof(Projectile.Setup))]
    public static class Projectile_Setup_FireShaman
    {
        private static void Postfix(Projectile __instance, Character __0, ItemDrop.ItemData __4)
        {
            try { FireShamanTactics.OnProjectileSetup(__instance, __0, __4); }
            catch (Exception e) { FirstN.Log("fs_shot_err", 3, FireShaman.Tag + "弾を覚えるところで例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Projectile), "OnHit")]
    public static class Projectile_OnHit_FireShaman
    {
        private static void Postfix(Projectile __instance, Vector3 __1, bool __2)
        {
            try { FireShamanTactics.OnProjectileHit(__instance, __1, __2); }
            catch (Exception e) { FirstN.Log("fs_floor_err", 3, FireShaman.Tag + "燃える床で例外: " + e.Message); }
        }
    }
}
