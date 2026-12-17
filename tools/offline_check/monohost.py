"""ゲーム同梱の Mono（mono-2.0-bdwgc.dll）を ctypes で立ち上げ、.NET の exe を走らせる。
Valheim は起動しない。ゲームのファイルは読むだけ。

使い方: python monohost.py [-p 探す dir]... [-f 先に探す dir]... <exe> [exe への引数...]
  -p: ゲームの Managed の後に探す（BepInEx/core など）
  -f: ゲームの Managed より先に探す（別の版の assembly_valheim を当てたいとき）
"""
import ctypes, os, sys, time

GAME = r"C:\Program Files (x86)\Steam\steamapps\common\Valheim"
MONO_DLL = os.path.join(GAME, r"MonoBleedingEdge\EmbedRuntime\mono-2.0-bdwgc.dll")
MANAGED = os.path.join(GAME, r"valheim_Data\Managed")
ETC = os.path.join(GAME, r"MonoBleedingEdge\etc")


def main(argv):
    extra, first = [], []
    while len(argv) >= 2 and argv[0] in ("-p", "-f"):
        (extra if argv[0] == "-p" else first).append(os.path.abspath(argv[1])); argv = argv[2:]
    if len(argv) < 1:
        print(__doc__); return 2
    exe = os.path.abspath(argv[0])
    t0 = time.time()
    os.add_dll_directory(os.path.dirname(MONO_DLL))
    m = ctypes.CDLL(MONO_DLL)
    m.mono_jit_init_version.restype = ctypes.c_void_p
    m.mono_jit_init_version.argtypes = [ctypes.c_char_p, ctypes.c_char_p]
    m.mono_domain_assembly_open.restype = ctypes.c_void_p
    m.mono_domain_assembly_open.argtypes = [ctypes.c_void_p, ctypes.c_char_p]
    m.mono_jit_exec.restype = ctypes.c_int
    m.mono_jit_exec.argtypes = [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_int, ctypes.POINTER(ctypes.c_char_p)]
    m.mono_set_dirs.argtypes = [ctypes.c_char_p, ctypes.c_char_p]
    m.mono_set_assemblies_path.argtypes = [ctypes.c_char_p]
    m.mono_config_parse.argtypes = [ctypes.c_char_p]

    enc = lambda s: s.encode("utf-8")
    m.mono_set_dirs(enc(MANAGED), enc(ETC))
    # Unity と同じく、クラスライブラリはゲームの Managed から引く。exe の置き場も足す
    m.mono_set_assemblies_path(enc(os.pathsep.join(first + [MANAGED, os.path.dirname(exe)] + extra)))
    m.mono_config_parse(None)
    dom = m.mono_jit_init_version(b"offline_check", b"v4.0.30319")
    if not dom:
        print("mono_jit_init_version failed"); return 3
    asm = m.mono_domain_assembly_open(dom, enc(exe))
    if not asm:
        print("cannot open " + exe); return 4
    args = [exe] + argv[1:]
    arr = (ctypes.c_char_p * len(args))(*[enc(a) for a in args])
    sys.stdout.flush()
    rc = m.mono_jit_exec(dom, asm, len(args), arr)
    sys.stdout.flush()
    print(f"[monohost] exit={rc} {time.time()-t0:.1f}s", flush=True)
    # mono_jit_cleanup はスレッドの後始末で固まることがあるので呼ばずに抜ける
    os._exit(rc)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
