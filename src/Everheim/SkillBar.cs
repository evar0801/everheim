using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>
    /// 技の枠の登録の口と、技の画面のドラッグ＆ドロップ（2026-11-21）。
    ///
    /// 作者の言葉:「スキルの設定の仕方やりにくすぎるでしょ。クリックで切り替えるのスキルの数多くなったら、まじでめんどくさいですよ。
    ///   技メニューで、保持しているスキルを一連で見れて、ドラッグアンドドロップではめられるAPIを作成しよう。」
    ///
    /// ① 登録の口（SkillBar.Register）
    ///   ほかの技（Everheim の中でも外の mod でも）が、技の画面の「アクティブ」の一覧と4つの枠（Z・X・C・回避のキー）に自分を載せる入り口。
    ///   載せたい物を SkillBarEntry で1つ渡すだけ: id・名前・アイコン・持っているか・出し方（・回避の仲間か・説明の窓）。
    ///   台帳（SkillCatalog）が登録された物をアクティブとして並べ、枠のキーで Fire を呼ぶ。回避の仲間（Dodge = true）は
    ///   ほかの回避の仲間と同じく4つの枠を通して1つだけ載り、回避の入り口（回避のキー・盾を構えてジャンプ・しゃがんでジャンプ）でも Fire が出る（DodgeChoice_Dodge）。
    ///   使い方の例:
    ///     SkillBar.Register(new SkillBarEntry {
    ///         Id = "mytech", NameJa = "技の名前", NameEn = "My Tech",
    ///         Icon = p => mySprite, Have = p => learned, Fire = (Player p, out string why) => MyTech.TryStart(p, out why) });
    ///
    /// ② ドラッグ＆ドロップ（SkillDragItem・SkillDropSlot）
    ///   一覧の行をつかんで枠へ落とすとはまる。枠からつかんで別の枠へ落とすと入れ替わる。枠からつかんで枠の外へ落とす・枠を右クリックすると外れる
    ///   （Z・X・C はその段の武器の技に戻る・回避のキーは空）。つかんでいる間はバニラの持ち物のドラッグと同じ部品（InventoryGui.m_dragItemPrefab）がカーソルについてくる。
    ///   はめる・外すのは休息中だけ（前の「押すと回る」と同じ SkillLoadout.RestOk）。
    /// </summary>
    public delegate bool SkillBarFire(Player p, out string why);

    /// <summary>技の枠に載せられる技1つ。</summary>
    public sealed class SkillBarEntry
    {
        /// <summary>一意の id（枠の保存に使う。英数字で、ほかの技とかぶらない物）。</summary>
        public string Id;
        public string NameJa;
        public string NameEn;
        public Func<Player, Sprite> Icon;
        /// <summary>このプレイヤーが持っているか（一覧に出る・枠で出せる）。null なら誰でも持っている。</summary>
        public Func<Player, bool> Have;
        /// <summary>枠のキーで出す。出せなければ false と理由。</summary>
        public SkillBarFire Fire;
        /// <summary>回避の仲間か（4つの枠を通して1つだけ・回避の入り口でも出る）。</summary>
        public bool Dodge;
        /// <summary>説明の窓（数値だけ）。null なら出さない。</summary>
        public Func<Player, string> Tip;
    }

    public static class SkillBar
    {
        private const string Tag = "[Everheim/技の枠]";
        private static readonly List<SkillBarEntry> _list = new List<SkillBarEntry>();

        /// <summary>登録する（同じ id があれば差し替える）。</summary>
        public static bool Register(SkillBarEntry e)
        {
            if (e == null || string.IsNullOrEmpty(e.Id) || e.Fire == null) { Plugin.Log.LogWarning($"{Tag} 登録できない（id か Fire が無い）"); return false; }
            if (e.Id == ActiveBar.Empty || IsBuiltIn(e.Id)) { Plugin.Log.LogWarning($"{Tag} 登録できない（id「{e.Id}」は Everheim の技と同じ）"); return false; }
            _list.RemoveAll(x => string.Equals(x.Id, e.Id, StringComparison.OrdinalIgnoreCase));
            _list.Add(e);
            Plugin.Log.LogInfo($"{Tag} 登録: {e.Id}{(e.Dodge ? "（回避の仲間）" : "")}");
            SkillLoadout.RefreshLater();
            return true;
        }

        public static bool Unregister(string id)
        {
            bool r = _list.RemoveAll(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
            if (r) SkillLoadout.RefreshLater();
            return r;
        }

        public static IList<SkillBarEntry> Entries => _list.AsReadOnly();

        /// <summary>id が載っている枠（0〜3。無ければ -1）。</summary>
        public static int SlotOf(Player p, string id) => ActiveBar.SlotOf(SkillSystem.Of(p), id);

        /// <summary>枠 slot に id を載せる（休息の縛りは見ない。画面からは SkillDropSlot が見る）。id が null なら外す。</summary>
        public static bool Put(Player p, int slot, string id)
        {
            SkillState st = SkillSystem.Of(p);
            if (st == null || slot < 0 || slot >= ActiveBar.Count) return false;
            ActiveBar.Set(p, st, slot, id);
            return true;
        }

        internal static SkillBarEntry Find(string id) =>
            string.IsNullOrEmpty(id) ? null : _list.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));

        internal static bool IsBuiltIn(string id) =>
            new[] { DodgeChoice.Roll, PassiveIds.Step, SkillCatalog.Shukuchi, SkillCatalog.Backstep, SkillCatalog.Taunt }
                .Any(x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));

        internal static bool Has(Player p, SkillBarEntry e)
        {
            try { return e.Have == null || e.Have(p); }
            catch (Exception ex) { FirstN.Log("sb_have_" + e.Id, 2, $"{Tag} {e.Id} の Have で落ちた: {ex.Message}"); return false; }
        }

        internal static bool FireOf(Player p, SkillBarEntry e, out string why)
        {
            why = "";
            try { return e.Fire(p, out why); }
            catch (Exception ex) { why = ex.Message; FirstN.Log("sb_fire_" + e.Id, 3, $"{Tag} {e.Id} の Fire で落ちた: {ex.Message}"); return false; }
        }

        internal static string NameOf(SkillBarEntry e) => (SkillSystemUi.Ja() ? e.NameJa : e.NameEn) ?? e.NameJa ?? e.NameEn ?? e.Id;

        internal static Sprite IconOf(Player p, SkillBarEntry e)
        {
            try { return e.Icon?.Invoke(p); } catch { return null; }
        }

        internal static string TipOf(Player p, SkillBarEntry e)
        {
            try { return e.Tip?.Invoke(p) ?? ""; } catch { return ""; }
        }

        // ------------------------------------------------ ドラッグ

        /// <summary>今つかんでいる物（無ければ null）。</summary>
        internal static SkillDragItem Dragging;
        private static GameObject _ghost;

        internal static void BeginGhost(Sprite icon, Vector2 at)
        {
            EndGhost();
            InventoryGui g = InventoryGui.instance;
            if (g == null) return;
            try
            {
                if (g.m_dragItemPrefab != null)
                {
                    _ghost = UnityEngine.Object.Instantiate(g.m_dragItemPrefab, g.transform);
                    foreach (Transform t in _ghost.GetComponentsInChildren<Transform>(true))
                    {
                        if (t == _ghost.transform) continue;
                        string n = t.name.ToLowerInvariant();
                        if (n == "icon") { Image im = t.GetComponent<Image>(); if (im != null) { im.sprite = icon; im.enabled = icon != null; } }
                        else if (t.GetComponent<TMPro.TMP_Text>() != null || t.GetComponent<Text>() != null) t.gameObject.SetActive(false);
                        else if (n.Contains("durability") || n.Contains("quality") || n.Contains("equiped") || n.Contains("queued") || n.Contains("noteleport") || n.Contains("food")) t.gameObject.SetActive(false);
                    }
                }
                else
                {
                    _ghost = new GameObject("everheim_drag", typeof(RectTransform), typeof(Image));
                    _ghost.transform.SetParent(g.transform, false);
                    ((RectTransform)_ghost.transform).sizeDelta = new Vector2(56f, 56f);
                    Image im = _ghost.GetComponent<Image>();
                    im.sprite = icon;
                    im.preserveAspect = true;
                }
                // 落とす先の当たりを塞がない
                foreach (Graphic gr in _ghost.GetComponentsInChildren<Graphic>(true)) gr.raycastTarget = false;
                CanvasGroup cg = _ghost.GetComponent<CanvasGroup>() ?? _ghost.AddComponent<CanvasGroup>();
                cg.blocksRaycasts = false;
                cg.interactable = false;
                _ghost.SetActive(true);
                _ghost.transform.SetAsLastSibling();
                MoveGhost(at);
            }
            catch (Exception e) { FirstN.Log("sb_ghost", 2, $"{Tag} つかんだ技の絵を出せなかった: {e.Message}"); }
        }

        internal static void MoveGhost(Vector2 at)
        {
            if (_ghost != null) _ghost.transform.position = new Vector3(at.x, at.y, _ghost.transform.position.z);   // バニラの持ち物のドラッグと同じく画面の座標をそのまま置く
        }

        internal static void EndGhost()
        {
            if (_ghost != null) { _ghost.SetActive(false); UnityEngine.Object.Destroy(_ghost); }
            _ghost = null;
        }

        /// <summary>取りこぼしの掃除（つかんだ元が作り直しで消えたとき・ボタンを離したのに残っているとき）。</summary>
        internal static void Tick()
        {
            if (_ghost == null) return;
            if (!SkillLoadout.IsOpen() || !Input.GetMouseButton(0)) { Dragging = null; EndGhost(); }
        }
    }

    /// <summary>つかめる物（一覧の行・枠）。</summary>
    internal sealed class SkillDragItem : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        public string Id;
        /// <summary>枠からつかんだときの枠（一覧からなら -1）。</summary>
        public int FromSlot = -1;
        public Sprite Icon;
        /// <summary>どこかの枠に落ちたか（落ちなければ、枠からつかんだ物は外す）。</summary>
        internal bool Dropped;

        public void OnBeginDrag(PointerEventData ev)
        {
            if (ev.button != PointerEventData.InputButton.Left || string.IsNullOrEmpty(Id)) return;
            Dropped = false;
            SkillBar.Dragging = this;
            SkillBar.BeginGhost(Icon, ev.position);
        }

        public void OnDrag(PointerEventData ev)
        {
            if (SkillBar.Dragging == this) SkillBar.MoveGhost(ev.position);
        }

        public void OnEndDrag(PointerEventData ev)
        {
            if (SkillBar.Dragging != this) return;
            SkillBar.Dragging = null;
            SkillBar.EndGhost();
            if (!Dropped && FromSlot >= 0) SkillDropSlot.Apply(FromSlot, null, -1);   // 枠から外へ落とした＝外す
        }
    }

    /// <summary>落とせる枠（4つ）。右クリックで外す。</summary>
    internal sealed class SkillDropSlot : MonoBehaviour, IDropHandler, IPointerEnterHandler, IPointerExitHandler, IPointerClickHandler
    {
        public int Slot;
        public Image Back;
        public Color Normal, Hover;

        public void OnDrop(PointerEventData ev)
        {
            SkillDragItem d = SkillBar.Dragging;
            if (d == null) return;
            d.Dropped = true;
            if (Back != null) Back.color = Normal;
            if (d.FromSlot == Slot) return;
            Apply(Slot, d.Id, d.FromSlot);
        }

        public void OnPointerEnter(PointerEventData ev) { if (SkillBar.Dragging != null && Back != null) Back.color = Hover; }
        public void OnPointerExit(PointerEventData ev) { if (Back != null) Back.color = Normal; }

        public void OnPointerClick(PointerEventData ev)
        {
            if (ev.button == PointerEventData.InputButton.Right && SkillBar.Dragging == null) Apply(Slot, null, -1);
        }

        /// <summary>枠 slot に id を載せる（null は外す）。from が枠なら、slot にあった物を from へ移す（入れ替え）。休息中だけ。</summary>
        internal static void Apply(int slot, string id, int from)
        {
            Player p = Player.m_localPlayer;
            SkillState st = SkillSystem.Of(p);
            if (st == null) return;
            if (!SkillLoadout.RestOk(p)) return;
            if (id != null && DodgeChoice.IsDodge(id)) slot = ActiveBar.DodgeSlot;   // 回避の仲間は4つ目だけ（ActiveBar.Set・2026-11-21）
            else if (id != null && slot == ActiveBar.DodgeSlot) return;           // 4つ目には回避の仲間だけ
            string before = ActiveBar.ActiveOn(st, slot)?.Id;
            if (id == null && before == null) return;   // もう空（武器の技）
            if (from == slot) from = -1;
            ActiveBar.Set(p, st, slot, id);
            // 入れ替え: 回避の仲間どうしは2つ並べられないので、そのときは入れ替えずに置き換える
            if (from >= 0 && before != null && id != null && !(DodgeChoice.IsDodge(before) && DodgeChoice.IsDodge(id)))
                ActiveBar.Set(p, st, from, before);
            SkillLoadout.RefreshLater();
        }
    }
}
