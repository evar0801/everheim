using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// SkillsReworked 2.0.0（`M2Valheim.SkillsReworked`）への橋渡し。参照は全部反射で、居なければ何もしない。
    ///
    /// 2.0.0 を逆コンパイルして確かめた土台（2026-10-21・[V-296追記]）:
    ///   ・スキルは常に属性（筋力・器用・知力・持久力）のレベル。`AttributeApplyService.Apply` が、
    ///     `AttributeMappingService.IsManagedSkill(type)` が true のスキルの m_level を属性のレベルで上書きする。
    ///     IsManagedSkill は「None・999・キャラクターのレベル・属性」以外の全部で true（一覧に無い mod のスキルは持久力に寄る）。
    ///   ・キャラクターのレベルと属性も、スキル（m_skillData の1件）として持っている。
    ///     `SkillsReworkedPlugin.LevelSkillType`（静的プロパティ）・`AttributeRegistry.IsAttribute(SkillType)`。
    ///   ・`Skills.GetSkillList` の後置きが、キャラクターのレベルと属性の定義も一覧に入れて返す。
    ///
    /// 🔴 Everheim は SkillsReworked より先に読まれる（[V-296追記] の HANDOFF の記録・LogOutput.log の並び）ので、
    ///    Awake の時点では型が無い。<see cref="Init"/> は ZNetScene.Awake の後に呼ぶ（何度呼んでもよい）。
    /// </summary>
    /// <summary>
    /// 104_VanillaGrowth — SkillsReworked の属性から外し、バニラどおり「使って上がる」に戻すスキル（2026-11-14 作者
    /// 「走り・跳ぶ・泳ぐ・乗るに関しては、バニラのレベルアップ方式でいいよ」）。
    /// SkillsReworked 2.0.0 は `SkillsRaiseSkillPatch.Prefix`（Skills.RaiseSkill の前置き）がどのスキルでも false を返して上がりを止め、
    /// `AttributeApplyService.Apply` が管理下のスキルの値を属性の値で上書きする。ここに挙げたスキルは
    ///   ①IsManagedSkill を false にして上書きさせない（毒耐性と同じ `Unmanaged`）
    ///   ②SkillsReworked の前置きを飛ばして、バニラの RaiseSkill を通す。
    /// 死んだときは Everheim の「全スキル −1」の対象になる（SkillsReworked の持ち物ではなくなるので）。
    /// </summary>
    internal static class VanillaGrowthConfig
    {
        public const string Section = "104_VanillaGrowth";
        public const string Default = "Run,Jump,Swim,Ride";
        public static ConfigEntry<string> Skills_;

        public static void Bind(ConfigFile config)
        {
            Skills_ = config.Bind(Section, "Skills", Default,
                "SkillsReworked の属性から外し、バニラどおり使って上がるようにするスキル（バニラの SkillType の名前をカンマ区切り）。空なら何もしない。"
                + "今の値は外した時点の属性の値から育ち始める。");
            ServerConfig.Register("vgSkills", () => Skills_.Value);
        }

        /// <summary>今の一覧（サーバーの値を優先）。</summary>
        public static HashSet<Skills.SkillType> Current()
        {
            var set = new HashSet<Skills.SkillType>();
            string v = Skills_ == null ? Default : ServerConfig.GetString("vgSkills", Skills_.Value);
            foreach (string name in (v ?? "").Split(',').Select(x => x.Trim()).Where(x => x.Length > 0))
            {
                Skills.SkillType t;
                if (Enum.TryParse(name, true, out t)) set.Add(t);
                else FirstN.Log("vg_name", 5, SkillsReworkedBridge.Tag + " 104_VanillaGrowth: 知らないスキル名: " + name);
            }
            return set;
        }
    }

    internal static class SkillsReworkedBridge
    {
        public const string Guid = "M2Valheim.SkillsReworked";
        public const string Tag = "[Everheim/SkillsReworked]";

        /// <summary>毒耐性など、Everheim が「属性で上書きさせない」スキル。IsManagedSkill の後置きが false を返す。</summary>
        internal static readonly HashSet<Skills.SkillType> Unmanaged = new HashSet<Skills.SkillType>();

        internal static bool Tried;
        internal static bool Found;
        internal static bool Patched;
        internal static string Version = "-";
        internal static readonly List<string> Missing = new List<string>();

        private static MethodInfo _isManaged;     // AttributeMappingService.IsManagedSkill(SkillType)
        private static MethodInfo _isAttribute;   // AttributeRegistry.IsAttribute(SkillType)
        private static PropertyInfo _levelType;   // SkillsReworkedPlugin.LevelSkillType

        internal static void Init()
        {
            if (Tried) return;
            Tried = true;
            try
            {
                BepInEx.PluginInfo info;
                if (!Chainloader.PluginInfos.TryGetValue(Guid, out info) || info == null || info.Instance == null)
                {
                    Plugin.Log.LogInfo($"{Tag} SkillsReworked が居ないので何もしない");
                    return;
                }
                Version = info.Metadata != null && info.Metadata.Version != null ? info.Metadata.Version.ToString() : "?";
                Assembly asm = info.Instance.GetType().Assembly;
                Type mapping = asm.GetType("SkillsReworked.Systems.Attributes.AttributeMappingService", false);
                Type registry = asm.GetType("SkillsReworked.Bootstrap.AttributeRegistry", false);
                Type plugin = asm.GetType("SkillsReworked.Bootstrap.SkillsReworkedPlugin", false);
                _isManaged = mapping != null ? mapping.GetMethod("IsManagedSkill", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Skills.SkillType) }, null) : null;
                _isAttribute = registry != null ? registry.GetMethod("IsAttribute", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Skills.SkillType) }, null) : null;
                _levelType = plugin != null ? plugin.GetProperty("LevelSkillType", BindingFlags.Public | BindingFlags.Static) : null;
                if (_isManaged == null) Missing.Add("AttributeMappingService.IsManagedSkill");
                if (_isAttribute == null) Missing.Add("AttributeRegistry.IsAttribute");
                if (_levelType == null) Missing.Add("SkillsReworkedPlugin.LevelSkillType");
                Found = Missing.Count == 0;
                if (_isManaged != null)
                {
                    new Harmony(Plugin.PluginGuid).Patch(_isManaged,
                        postfix: new HarmonyMethod(typeof(SkillsReworkedBridge), nameof(IsManagedPostfix)));
                    Patched = true;
                }
                PatchVanillaGrowth(asm);
                Plugin.Log.LogInfo($"{Tag} ready version={Version} patched={(Patched ? 1 : 0)} missing={(Missing.Count == 0 ? "-" : string.Join(",", Missing))}");
            }
            catch (Exception e)
            {
                Missing.Add("例外: " + e.Message);
                Plugin.Log.LogWarning($"{Tag} 準備で落ちた: {e}");
            }
        }

        private static MethodInfo _srRaisePrefix;

        /// <summary>SkillsReworked の RaiseSkill の前置きに割り込み、104_VanillaGrowth のスキルだけバニラへ通す。</summary>
        private static void PatchVanillaGrowth(Assembly asm)
        {
            Type t = asm.GetType("SkillsReworked.Patches.SkillSystem.SkillsRaiseSkillPatch", false)
                     ?? asm.GetTypes().FirstOrDefault(x => x.Name == "SkillsRaiseSkillPatch");
            _srRaisePrefix = t == null ? null : AccessTools.Method(t, "Prefix");
            if (_srRaisePrefix == null) { Missing.Add("SkillsRaiseSkillPatch.Prefix"); return; }
            new Harmony(Plugin.PluginGuid + ".vanillagrowth").Patch(_srRaisePrefix,
                prefix: new HarmonyMethod(typeof(SkillsReworkedBridge), nameof(SrRaisePrefixPrefix)));
            RefreshVanillaGrowth();
            SelfCheckVanillaGrowth();
        }

        /// <summary>起動時に1回: 対象（例 Run）は SkillsReworked の前置きを通り（true）管理外、対象外（Swords）は止まり（false）管理下のままか。</summary>
        private static void SelfCheckVanillaGrowth()
        {
            try
            {
                Skills.SkillType on = _vanillaGrowth.Count > 0 ? _vanillaGrowth.First() : Skills.SkillType.Run;
                bool onPass = (bool)_srRaisePrefix.Invoke(null, new object[] { null, on, 1f });
                bool offPass = (bool)_srRaisePrefix.Invoke(null, new object[] { null, Skills.SkillType.Swords, 1f });
                bool? onManaged = IsManaged(on), offManaged = IsManaged(Skills.SkillType.Swords);
                bool ok = _vanillaGrowth.Count == 0 || (onPass && !offPass && onManaged == false && offManaged == true);
                Plugin.Log.LogInfo($"{Tag} 104_VanillaGrowth 自己検査 {(ok ? "OK" : "NG")}: {on} 通す={onPass} 管理={onManaged} / Swords 通す={offPass} 管理={offManaged}");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{Tag} 104_VanillaGrowth 自己検査で落ちた: {(e.InnerException ?? e).Message}"); }
        }

        private static readonly HashSet<Skills.SkillType> _vanillaGrowth = new HashSet<Skills.SkillType>();
        private static string _vgSig;

        /// <summary>一覧を読み直す（設定がサーバーから届いたら変わる）。外したものは Unmanaged へ、戻したものは Unmanaged から抜く。</summary>
        internal static void RefreshVanillaGrowth()
        {
            HashSet<Skills.SkillType> now = VanillaGrowthConfig.Current();
            string sig = string.Join(",", now.OrderBy(x => (int)x));
            if (sig == _vgSig) return;
            foreach (Skills.SkillType old in _vanillaGrowth) Unmanaged.Remove(old);
            _vanillaGrowth.Clear();
            foreach (Skills.SkillType t in now) { _vanillaGrowth.Add(t); Unmanaged.Add(t); }
            _vgSig = sig;
            Plugin.Log.LogInfo($"{Tag} バニラどおり使って上がるスキル: {(sig.Length == 0 ? "なし" : string.Join(",", now.Select(x => x.ToString())))}");
        }

        /// <summary>SkillsReworked の前置き（どのスキルでも false＝上がりを止める）の前。対象なら前置きを飛ばし、true（元の RaiseSkill を走らせる）を返させる。</summary>
        private static bool SrRaisePrefixPrefix(Skills.SkillType skillType, ref bool __result)
        {
            MaybeRefresh();
            if (!_vanillaGrowth.Contains(skillType)) return true;
            __result = true;
            return false;
        }

        private static float _nextRefresh;

        /// <summary>サーバーの設定は後から届くので、数秒おきに一覧を読み直す。</summary>
        private static void MaybeRefresh()
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now < _nextRefresh || _srRaisePrefix == null) return;
            _nextRefresh = now + 5f;
            try { RefreshVanillaGrowth(); } catch (Exception e) { FirstN.Log("vg_refresh", 3, $"{Tag} 一覧の読み直しで落ちた: {e.Message}"); }
        }

        private static void IsManagedPostfix(Skills.SkillType skillType, ref bool __result)
        {
            MaybeRefresh();
            if (__result && Unmanaged.Contains(skillType)) __result = false;
        }

        /// <summary>SkillsReworked が持っている（キャラクターのレベル・属性）か、属性で上書きする（管理下の）スキルか。居なければ false。</summary>
        internal static bool OwnsOrManages(Skills.SkillType type)
        {
            if (!Found) return false;
            try
            {
                if ((Skills.SkillType)_levelType.GetValue(null, null) == type) return true;
                if ((bool)_isAttribute.Invoke(null, new object[] { type })) return true;
                return (bool)_isManaged.Invoke(null, new object[] { type });
            }
            catch (Exception e)
            {
                FirstN.Log("sr_owns", 3, $"{Tag} 判定で落ちた（SkillsReworked の外として扱う）: {(e.InnerException ?? e).Message}");
                return false;
            }
        }

        /// <summary>IsManagedSkill の結果（Everheim の後置きを通った後）。居なければ null。</summary>
        internal static bool? IsManaged(Skills.SkillType type)
        {
            if (_isManaged == null) return null;
            try { return (bool)_isManaged.Invoke(null, new object[] { type }); }
            catch { return null; }
        }

        internal static Skills.SkillType? LevelSkill()
        {
            if (_levelType == null) return null;
            try { return (Skills.SkillType)_levelType.GetValue(null, null); }
            catch { return null; }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class SkillsReworkedBridge_ZNetScene_Awake
    {
        private static void Postfix()
        {
            try { SkillsReworkedBridge.Init(); }
            catch (Exception e) { Plugin.Log.LogWarning($"{SkillsReworkedBridge.Tag} 準備で落ちた: {e.Message}"); }
        }
    }
}
