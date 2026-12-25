#!/bin/bash
# 生成自包含 Mod 发布包（payload + 源码 + 部署/适配脚本 + 指纹清单）
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$HERE/.." && pwd)"
APP="${MELVOR_APP:-$HOME/Library/Application Support/Steam/steamapps/common/Melvor Idle 2/Melvor2.app}"
STAMP="$(date +%Y%m%d_%H%M)"
VER="${MODPACK_VERSION:-2026.12.25-r2}"
OUT="$ROOT/release"
PKG="$OUT/MelvorModPack"
ZIP="$OUT/MelvorIdle2_ModPack_macOS_arm64_${STAMP}.zip"

echo "==> 清理旧构建目录"
rm -rf "$PKG" "$OUT"/*.zip
mkdir -p "$PKG/payload/mods" "$PKG/src/Loader" "$PKG/src/Mods/TimQoL" "$PKG/src/Multitask"

echo "==> 复制 payload（override.cfg / 加载器 / Mod DLL 与配置）"
cp "$APP/Contents/MacOS/override.cfg" "$PKG/payload/override.cfg"
cp -R "$APP/Contents/Resources/data_MelvorModLoader_macos_arm64" "$PKG/payload/"

# 仅复制运行必需的配置与 DLL，排除 backups、*.bak*、日志
for f in "$APP/Contents/Resources/mods"/*; do
  [ -e "$f" ] || continue
  base="$(basename "$f")"
  case "$base" in
    backups|_modpack_backups|.modpack_fingerprint.json) continue ;;
  esac
  case "$base" in
    *.bak|*.bak_*) continue ;;
  esac
  cp -R "$f" "$PKG/payload/mods/"
done
# 清理 mod 子目录中的备份/临时文件
find "$PKG/payload/mods" -type f \( -name "*.bak*" -o -name "*.b64" -o -name "*.orig" \) -delete

echo "==> 复制源码（用于游戏更新后自动重编译适配）"
cp "$ROOT"/Loader/*.cs "$ROOT"/Loader/*.csproj "$PKG/src/Loader/"
cp "$ROOT"/Mods/TimQoL/*.cs "$ROOT"/Mods/TimQoL/*.csproj "$PKG/src/Mods/TimQoL/"
mkdir -p "$PKG/src/Multitask/CheatMenu" "$PKG/src/Multitask/ActionQueue" "$PKG/src/Multitask/Shared" "$PKG/src/Multitask/Multitask"
cp "$ROOT"/Multitask/CheatMenu/Style.cs "$PKG/src/Multitask/CheatMenu/"
cp "$ROOT"/Multitask/ActionQueue/Targets.cs "$PKG/src/Multitask/ActionQueue/"
cp "$ROOT"/Multitask/Shared/WindowKey.cs "$PKG/src/Multitask/Shared/"
cp "$ROOT"/Multitask/Multitask/*.cs "$ROOT"/Multitask/Multitask/*.csproj "$PKG/src/Multitask/Multitask/"
# 源码中的绝对路径改为 $(HOME)，便于跨机器/跨用户部署
python3 - "$PKG/src" "$HOME" << 'PY'
import os,sys
root,home=sys.argv[1],sys.argv[2]
for dp,_,fs in os.walk(root):
    for fn in fs:
        if not fn.endswith('.csproj'): continue
        p=os.path.join(dp,fn)
        s=open(p,encoding='utf-8').read()
        open(p,'w',encoding='utf-8').write(s.replace(home,'$(HOME)'))
PY

echo "==> 复制脚本并生成 manifest.json"
cp "$HERE/mod_guard.sh" "$HERE/install.command" "$HERE/com.timsouly.melvor2.modguard.plist" "$HERE/使用说明.txt" "$PKG/"
cp "$ROOT/README.md" "$PKG/README.md"
cp -R "$ROOT/docs" "$PKG/docs"
chmod 755 "$PKG/mod_guard.sh" "$PKG/install.command"
chmod 644 "$PKG/com.timsouly.melvor2.modguard.plist"

python3 - "$PKG" "$APP" "$VER" << 'PY'
import os,sys,json,hashlib,subprocess,datetime
pkg,app,ver=sys.argv[1],sys.argv[2],sys.argv[3]
gd=os.path.join(app,'Contents/Resources/data_GamesByMalcs.Melvor2_macos_arm64')
def sha(p):
    h=hashlib.sha256()
    with open(p,'rb') as f:
        for b in iter(lambda:f.read(1<<20),b''): h.update(b)
    return h.hexdigest()
def plist(k):
    return subprocess.check_output(['/usr/libexec/PlistBuddy','-c',f'Print :{k}',os.path.join(app,'Contents/Info.plist')],text=True).strip()
files={}
for dp,_,fs in os.walk(os.path.join(pkg,'payload')):
    for fn in fs:
        p=os.path.join(dp,fn)
        files[os.path.relpath(p,pkg)]=sha(p)
man={
 "modpack_version":ver,
 "built_at":datetime.datetime.now().isoformat(timespec='seconds'),
 "target":"macOS arm64 / Melvor Idle 2 (Early Access)",
 "game_version":plist('CFBundleShortVersionString'),
 "game_dll_sha256":sha(os.path.join(gd,'GamesByMalcs.Melvor2.dll')),
 "godotsharp_sha256":sha(os.path.join(gd,'GodotSharp.dll')),
 "payload_files":len(files),
 "payload_sha256":files,
 "adapt_note":"游戏更新后运行 install.command -> 2（重新编译适配）；若源码级 API 破坏性变更导致编译失败，脚本会自动回滚并输出错误日志。"
}
open(os.path.join(pkg,'manifest.json'),'w',encoding='utf-8').write(json.dumps(man,ensure_ascii=False,indent=2))
print('payload files:',len(files))
PY

echo "==> 压缩发布包: $ZIP"
(cd "$OUT" && zip -q -r -y "$ZIP" "MelvorModPack")
echo "==> 完成"
ls -lh "$ZIP"
