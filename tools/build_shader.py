"""Compiles src/BadVault/Assets/DarkPaper.hlsl to DarkPaper.ps, with the compiler that comes with Windows.

Run it after changing the .hlsl, and commit both: the app only needs the .ps, so building it needs no extra tools.
"""
import ctypes
import pathlib

assets = pathlib.Path(__file__).resolve().parent.parent / "src" / "BadVault" / "Assets"
source = (assets / "DarkPaper.hlsl").read_bytes()
compiler = ctypes.WinDLL("d3dcompiler_47.dll")
code, errors = ctypes.c_void_p(), ctypes.c_void_p()


def blob(pointer):
    """The bytes of an ID3DBlob (its methods 3 and 4: GetBufferPointer, GetBufferSize)."""
    methods = ctypes.cast(ctypes.cast(pointer, ctypes.POINTER(ctypes.c_void_p))[0], ctypes.POINTER(ctypes.c_void_p))
    data = ctypes.WINFUNCTYPE(ctypes.c_void_p, ctypes.c_void_p)(methods[3])(pointer)
    size = ctypes.WINFUNCTYPE(ctypes.c_size_t, ctypes.c_void_p)(methods[4])(pointer)
    return ctypes.string_at(data, size)


compiler.D3DCompile.argtypes = [ctypes.c_char_p, ctypes.c_size_t, ctypes.c_char_p, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_char_p,
                                ctypes.c_char_p, ctypes.c_uint, ctypes.c_uint, ctypes.c_void_p, ctypes.c_void_p]
result = compiler.D3DCompile(source, len(source), b"DarkPaper.hlsl", None, None, b"main", b"ps_2_0", 1 << 15, 0, ctypes.byref(code), ctypes.byref(errors))
if errors.value:
    print(blob(errors).decode(errors="replace"))
if result:
    raise SystemExit("not compiled")
(assets / "DarkPaper.ps").write_bytes(blob(code))
print("DarkPaper.ps:", len(blob(code)), "bytes")
