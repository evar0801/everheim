// NetCheck の負の対照（2026-11-27）: 拾うべき食い違いと、拾ってはいけない正しい形を、わざと並べた小さな dll。
// netcheck.py --selftest がこれを「自分の dll」として足し、下の EXPECT のとおりに出るかを見る。ゲームには入れない。
using UnityEngine;

public static class NetFixture
{
    const string Good = "evhfx_good";
    static readonly int HashKey = "evhfx_hash".GetStableHashCode();

    public static void Reg()
    {
        ZRoutedRpc.instance.Register<int, float>(Good, (s, a, b) => { });            // 正しい組（拾わない）
        ZRoutedRpc.instance.Register<int, float>("evhfx_types", (s, a, b) => { });   // 型が逆で呼ぶ（型が合わない）
        ZRoutedRpc.instance.Register<string>("evhfx_unused", (s, a) => { });         // 呼ばれない（知らせ）
        ZRoutedRpc.instance.Register<Vector3, ZPackage>("evhfx_ref", (s, a, b) => { }); // 参照型を変数で送る（拾わない）
        ZRoutedRpc.instance.Register<int>("evhfx_wrap_ok", (s, a) => { });            // 中継の関数から正しく呼ぶ（拾わない）
        ZRoutedRpc.instance.Register<string>("evhfx_wrap_type", (s, a) => { });       // 中継の関数から int を送る（型が合わない）
    }

    // トリガーを作るのに層を決めない（Default のまま＝弾が当たる。V-743 のタールの型）→ 拾う
    public static void TriggerBad()
    {
        var go = new GameObject("evhfx_trigger_bad");
        var bc = go.AddComponent<BoxCollider>();
        bc.isTrigger = true;
    }

    // 層を決めてからトリガーにする → 拾わない
    public static void TriggerOk()
    {
        var go = new GameObject("evhfx_trigger_ok");
        go.layer = LayerMask.NameToLayer("Ignore Raycast");
        var bc = go.AddComponent<BoxCollider>();
        bc.isTrigger = true;
    }

    // 名前を引数で受け取って口へ渡す中継（SwampRevenant.SendToServer の型）
    static void Send(string rpc, int v) => ZRoutedRpc.instance.InvokeRoutedRPC(rpc, v);
    static void SendTwice(string rpc) { Send(rpc, 1); Send(rpc, 2); }                   // 中継の中継

    public static void CallWrapped(ZDO z, int n)
    {
        Send("evhfx_wrap_ok", 1);
        Send("evhfx_wrap_type", 1);
        SendTwice("evhfx_wrap_typo");                                                   // 呼ぶ先なし（中継の中継）
        z.Set($"evhfx_cat{n}", 1f);
        Debug.Log(z.GetInt($"evhfx_cat{n}"));                                            // 入れ物が違う（つないだ鍵「evhfx_cat…」）
        z.Set("evhfx_tern", n > 2 ? 1 : 0);                                              // 値が条件式でも鍵を引く
        Debug.Log(z.GetFloat("evhfx_tern"));                                             // 入れ物が違う（書く Int／読む Float）
        z.Set("evhfx_tern_ok", n > 2 ? 5 : 6);
        Debug.Log(z.GetInt("evhfx_tern_ok"));                                            // 合う（拾わない）
    }

    public static void Call(ZNetView v, ZDO z, ZPackage pkg, Vector3 pos)
    {
        ZRoutedRpc.instance.InvokeRoutedRPC(0L, Good, 1, 2f);                 // 合う
        ZRoutedRpc.instance.InvokeRoutedRPC(0L, "evhfx_types", 2f, 1);        // 型が合わない
        ZRoutedRpc.instance.InvokeRoutedRPC("evhfx_typo", 1);                 // 呼ぶ先なし（routed）
        ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, "evhfx_ref", pos, pkg);   // 合う
        v.InvokeRPC("evhfx_view_typo");                                        // 呼ぶ先なし（view）
        z.Set("evhfx_key", 1.5f);
        int x = z.GetInt("evhfx_key");                                         // 入れ物が違う（書く Float／読む Int）
        z.Set("evhfx_bool", true);
        int y = z.GetInt("evhfx_bool");                                        // bool と int は同じ入れ物（拾わない）
        z.Set(HashKey, 3L);
        long w = z.GetLong("evhfx_hash");                                      // 鍵を static readonly int で書き、文字で読む（拾わない）
        float u = z.GetFloat(HashKey);                                         // 入れ物が違う（書く Long／読む Float）
        Debug.Log(x + y + w + u);
    }
}
