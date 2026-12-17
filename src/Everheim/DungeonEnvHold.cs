using System.Collections.Generic;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ダンジョンの中にいる間、暗い環境（Crypt・SunkenCrypt）を毎フレーム当て続ける（2026-11-26）。
    ///
    /// 作者の言葉:「task3.ダンジョンの壁沿いがめっちゃ明るい。多分地上扱いになってる。」（答え: 友人の画面で今日・外の昼の明るさと天気）
    ///
    /// 前は暗さを環境の箱（EnvZone＝物理のトリガー）だけに任せていた。友人の端末では、場所（Location）の中の箱（ゾーン1枚 64m）と、
    /// Everheim が足した部屋全体の箱（evh_sky_env）の2つが重なる。EnvZone.OnTriggerExit は「最後に Stay した箱」から出たときだけ
    /// 強制を外す作りなので、箱の境目・壁際では外れたり付いたりし、外れた間は外の天気と日の光（地上扱い）になる。
    /// ここでは箱に頼らず、自分が置いた部屋のどれか（＋2m）の中にいる間は SetForceEnvironment を毎フレーム呼び直す
    /// （同じ名前なら EnvMan の中で何もしない）。どの部屋からも出たら、ほかのダンジョンにもいないときだけ1回外す。
    /// </summary>
    internal class DungeonEnvHold : MonoBehaviour
    {
        private const float Margin = 2f;
        private static readonly List<DungeonEnvHold> All = new List<DungeonEnvHold>();
        private readonly List<Bounds> _rooms = new List<Bounds>();
        private string _env;
        private bool _holding;

        internal static void Attach(DungeonGenerator g, string env, string when)
        {
            if (g == null || string.IsNullOrEmpty(env)) return;
            DungeonEnvHold h = g.GetComponent<DungeonEnvHold>() ?? g.gameObject.AddComponent<DungeonEnvHold>();
            h._env = env;
            h._rooms.Clear();
            foreach (Room r in g.GetComponentsInChildren<Room>())
            {
                if (r == null || (r.m_size.x == 0 && r.m_size.z == 0)) continue;
                Vector3 s = r.transform.rotation * new Vector3(r.m_size.x, r.m_size.y, r.m_size.z);
                var b = new Bounds(r.transform.position, new Vector3(Mathf.Abs(s.x), Mathf.Abs(s.y), Mathf.Abs(s.z)));
                b.Expand(Margin * 2f);
                h._rooms.Add(b);
            }
            FirstN.Log("dg_env_hold", 6, $"{DungeonGrow.Tag} {g.name}: 中にいる間は環境 {env} を当て続ける（部屋 {h._rooms.Count}・{when}）");
        }

        internal bool Contains(Vector3 p)
        {
            foreach (Bounds b in _rooms) if (b.Contains(p)) return true;
            return false;
        }

        private void OnEnable() { if (!All.Contains(this)) All.Add(this); }

        private void OnDisable()
        {
            All.Remove(this);
            Release();
        }

        private void Release()
        {
            if (!_holding) return;
            _holding = false;
            if (EnvMan.instance == null || !string.IsNullOrEmpty(EnvMan.instance.m_debugEnv)) return;
            Player p = Player.m_localPlayer;
            if (p != null)
                foreach (DungeonEnvHold o in All)
                    if (o != this && o != null && o.Contains(p.transform.position)) return;   // 別の層・別のダンジョンが持つ
            EnvMan.instance.SetForceEnvironment("");
        }

        // EnvZone の OnTriggerExit（物理の段）より後に走るので、同じフレームのうちに当て直せる
        private void LateUpdate()
        {
            Player p = Player.m_localPlayer;
            EnvMan em = EnvMan.instance;
            if (p == null || em == null || _rooms.Count == 0) { Release(); return; }
            if (!Contains(p.transform.position)) { Release(); return; }
            if (!string.IsNullOrEmpty(em.m_debugEnv)) return;
            em.SetForceEnvironment(_env);
            _holding = true;
        }
    }
}
