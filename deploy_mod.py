"""把仓库里的 mod/ 配置与编译好的 DLL 部署到游戏 Mod 目录。

用法：
    python deploy_mod.py                      # 用默认 DLL 路径
    python deploy_mod.py <dll路径>            # 指定 DLL

DLL 被游戏占用时复制会失败（Device or resource busy）——先关游戏。
"""
import os
import shutil
import sys

REPO = os.path.dirname(os.path.abspath(__file__))
MOD_SRC = os.path.join(REPO, "mod")
MOD_DST = r"C:\Users\18229\Desktop\XD GAME\XD457\RimWorld\Mods\PannyTrainer_v2"
DLL_SRC = sys.argv[1] if len(sys.argv) > 1 else r"C:\RW_dev\PannyTrainer_new.dll"
DLL_DST = os.path.join(MOD_DST, "Assemblies", "PannyTrainer.dll")


def copy_mod_tree():
    if not os.path.isdir(MOD_SRC):
        print("!! 找不到 mod 目录:", MOD_SRC)
        return 0
    n = 0
    for root, _dirs, files in os.walk(MOD_SRC):
        rel = os.path.relpath(root, MOD_SRC)
        target = MOD_DST if rel == "." else os.path.join(MOD_DST, rel)
        os.makedirs(target, exist_ok=True)
        for f in files:
            dst = os.path.join(target, f)
            shutil.copy2(os.path.join(root, f), dst)
            print("XML ->", dst)
            n += 1
    return n


def copy_dll():
    if not os.path.isfile(DLL_SRC):
        print("!! 找不到 DLL:", DLL_SRC)
        return False
    os.makedirs(os.path.dirname(DLL_DST), exist_ok=True)
    try:
        shutil.copy2(DLL_SRC, DLL_DST)
    except OSError as e:
        print("!! 复制 DLL 失败（游戏可能正在运行）:", e)
        return False
    a = os.path.getsize(DLL_SRC)
    b = os.path.getsize(DLL_DST)
    print("DLL ->", DLL_DST, "size:", b)
    if a != b:
        print("!! 字节数不一致:", a, "vs", b)
        return False
    return True


if __name__ == "__main__":
    xml_count = copy_mod_tree()
    ok = copy_dll()
    print("----")
    print("XML 文件:", xml_count, "| DLL:", "OK" if ok else "FAILED")
    sys.exit(0 if ok else 1)
