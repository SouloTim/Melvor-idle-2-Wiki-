#!/bin/bash
# Melvor Idle 2 macOS arm64 Mod Pack — 部署 / 完整性恢复 / 游戏更新适配
# 用法: ./mod_guard.sh [status|install|adapt|guard|uninstall]
set -uo pipefail

PACK_DIR="$(cd "$(dirname "$0")" && pwd)"
APP="${MELVOR_APP:-$HOME/Library/Application Support/Steam/steamapps/common/Melvor Idle 2/Melvor2.app}"
CONTENTS="$APP/Contents"
RESOURCES="$CONTENTS/Resources"
LOADER_DIR="$RESOURCES/data_MelvorModLoader_macos_arm64"
GAME_DATA="$RESOURCES/data_GamesByMalcs.Melvor2_macos_arm64"
MODS_DIR="$RESOURCES/mods"
FP_FILE="$MODS_DIR/.modpack_fingerprint.json"
GUARD_LOG="$PACK_DIR/mod_guard.log"
MODE="${1:-status}"

log() { printf '%s\n' "$*" | tee -a "$GUARD_LOG"; }
die() { log "[错误] $*"; exit 1; }

# ---------- 指纹 ----------
fingerprint() {
  local ver dll godot
  ver="$(/usr/libexec/PlistBuddy -c 'Print :CFBundleShortVersionString' "$APP/Contents/Info.plist" 2>/dev/null || echo unknown)"
  dll="$(shasum -a 256 "$GAME_DATA/GamesByMalcs.Melvor2.dll" 2>/dev/null | awk '{print $1}' || echo missing)"
  godot="$(shasum -a 256 "$GAME_DATA/GodotSharp.dll" 2>/dev/null | awk '{print $1}' || echo missing)"
  printf '{"game_version":"%s","game_dll_sha256":"%s","godotsharp_sha256":"%s"}' "$ver" "$dll" "$godot"
}

game_running() { pgrep -f "Melvor2.app/Contents/MacOS/Melvor2" >/dev/null 2>&1; }

check_signature() { codesign -vvv "$APP" >/dev/null 2>&1; }

# ---------- 完整性 ----------
integrity() {
  local missing=0
  [ -f "$CONTENTS/MacOS/override.cfg" ] || { log "[缺失] Contents/MacOS/override.cfg"; missing=$((missing+1)); }
  [ -f "$LOADER_DIR/MelvorModLoader.dll" ] || { log "[缺失] 加载器 MelvorModLoader.dll"; missing=$((missing+1)); }
  [ -f "$MODS_DIR/TimQoL/TimQoL.dll" ] || { log "[缺失] TimQoL.dll"; missing=$((missing+1)); }
  [ -f "$MODS_DIR/Multitask/Multitask.dll" ] || { log "[缺失] Multitask.dll"; missing=$((missing+1)); }
  if [ -f "$CONTENTS/MacOS/override.cfg" ] && ! grep -q 'project/assembly_name="MelvorModLoader"' "$CONTENTS/MacOS/override.cfg"; then
    log "[异常] override.cfg 未指向 MelvorModLoader"; missing=$((missing+1))
  fi
  if ! check_signature; then
    log "[异常] 应用签名封印失效（Finder/Steam 可能弹「已损坏」）"; missing=$((missing+1))
  fi
  return $missing
}

# ---------- 从包内恢复（不覆盖用户配置与备份） ----------
restore_payload() {
  [ -d "$PACK_DIR/payload" ] || die "发布包缺少 payload 目录：$PACK_DIR"
  log "[恢复] 写入 override.cfg、加载器与 Mod DLL（保留现有 settings/backups）"
  mkdir -p "$CONTENTS/MacOS" "$RESOURCES" "$MODS_DIR"
  cp -n "$PACK_DIR/payload/override.cfg" "$CONTENTS/MacOS/override.cfg" 2>/dev/null || true
  cp -Rn "$PACK_DIR/payload/data_MelvorModLoader_macos_arm64" "$RESOURCES/" 2>/dev/null || true
  # 确保核心加载器 DLL 存在（若目标目录存在但 DLL 缺失）
  [ -f "$LOADER_DIR/MelvorModLoader.dll" ] || cp "$PACK_DIR/payload/data_MelvorModLoader_macos_arm64/MelvorModLoader.dll" "$LOADER_DIR/"
  mkdir -p "$MODS_DIR/TimQoL" "$MODS_DIR/Multitask"
  for f in "$PACK_DIR/payload/mods"/*; do
    [ -e "$f" ] || continue
    base="$(basename "$f")"
    case "$base" in
      settings.json|settings.json.*|lang.json|hotkeys.json|multitask.json|item_catalog.json|source_map.json|backups|_modpack_backups|.modpack_fingerprint.json)
        [ -e "$MODS_DIR/$base" ] || cp -R "$f" "$MODS_DIR/$base"
        ;;
      *)
        [ -e "$MODS_DIR/$base" ] || cp -R "$f" "$MODS_DIR/$base"
        ;;
    esac
  done
  # 核心 DLL 强制以包内版本为准（修复半损坏文件）
  cp "$PACK_DIR/payload/mods/TimQoL/TimQoL.dll" "$MODS_DIR/TimQoL/TimQoL.dll"
  cp "$PACK_DIR/payload/mods/Multitask/Multitask.dll" "$MODS_DIR/Multitask/Multitask.dll"
}

resign() {
  log "[签名] ad-hoc 重签 Melvor2.app..."
  codesign --force --deep --sign - "$APP" >/dev/null 2>&1 || die "codesign 失败"
  check_signature || die "重签后 codesign -vvv 仍不通过"
  log "[签名] 通过"
}

backup_dlls() {
  local bak="$MODS_DIR/_modpack_backups/$(date +%Y%m%d_%H%M%S)"
  mkdir -p "$bak"
  [ -f "$LOADER_DIR/MelvorModLoader.dll" ] && cp "$LOADER_DIR/MelvorModLoader.dll" "$bak/"
  [ -f "$MODS_DIR/TimQoL/TimQoL.dll" ] && cp "$MODS_DIR/TimQoL/TimQoL.dll" "$bak/"
  [ -f "$MODS_DIR/Multitask/Multitask.dll" ] && cp "$MODS_DIR/Multitask/Multitask.dll" "$bak/"
  printf '[备份] 旧 DLL -> %s\n' "$bak" >> "$GUARD_LOG"
  echo "$bak"
}

# ---------- 游戏更新后重编译适配 ----------
rebuild_from_source() {
  [ -d "$PACK_DIR/src" ] || die "发布包不含 src 源码，无法自动重编译适配"
  game_running && die "游戏正在运行，请先退出游戏再执行适配（DLL 被占用）"
  export PATH="$HOME/.dotnet:$PATH"
  command -v dotnet >/dev/null 2>&1 || die "未找到 .NET SDK（~/.dotnet/dotnet），无法重编译"
  local bak; bak="$(backup_dlls)"

  log "[编译] Loader..."
  dotnet build "$PACK_DIR/src/Loader/MelvorModLoader.csproj" -c Release \
    -p:GameData="$GAME_DATA" --nologo -v quiet >"$bak/build_loader.log" 2>&1 \
    || die "Loader 编译失败，详见 $bak/build_loader.log（游戏本体 API 可能有破坏性变更）"
  cp "$PACK_DIR/src/Loader/bin/Release/net10.0/osx-arm64/MelvorModLoader.dll" "$LOADER_DIR/MelvorModLoader.dll"

  rollback() {
    [ -f "$bak/MelvorModLoader.dll" ] && cp "$bak/MelvorModLoader.dll" "$LOADER_DIR/MelvorModLoader.dll"
    [ -f "$bak/TimQoL.dll" ] && cp "$bak/TimQoL.dll" "$MODS_DIR/TimQoL/TimQoL.dll"
    [ -f "$bak/Multitask.dll" ] && cp "$bak/Multitask.dll" "$MODS_DIR/Multitask/Multitask.dll"
  }

  log "[编译] Multitask..."
  dotnet build "$PACK_DIR/src/Multitask/Multitask/Multitask.csproj" -c Release \
    -p:GameApp="$APP" -p:GameData="$GAME_DATA" -p:LoaderDir="$LOADER_DIR" \
    --nologo -v quiet >"$bak/build_multitask.log" 2>&1 \
    || { rollback; die "Multitask 编译失败，已回滚，详见 $bak/build_multitask.log"; }

  log "[编译] TimQoL..."
  dotnet build "$PACK_DIR/src/Mods/TimQoL/TimQoL.csproj" -c Release \
    -p:GameApp="$APP" -p:GameData="$GAME_DATA" \
    --nologo -v quiet >"$bak/build_timqol.log" 2>&1 \
    || { rollback; die "TimQoL 编译失败，已回滚，详见 $bak/build_timqol.log"; }

  log "[编译] 3 个项目全部成功"
}

save_fingerprint() {
  python3 - "$FP_FILE" "$(fingerprint)" "$PACK_DIR/manifest.json" << 'PY'
import json,sys
fp=json.loads(sys.argv[2]); mp=json.load(open(sys.argv[3]))
out={**fp,"modpack_version":mp.get("modpack_version",""),"adapted_at":__import__("datetime").datetime.now().isoformat(timespec="seconds")}
open(sys.argv[1],"w").write(json.dumps(out,ensure_ascii=False,indent=2))
PY
}

# ---------- 启动日志健康度 ----------
health_report() {
  local logf="$RESOURCES/MelvorModLoader.log"
  if [ ! -f "$logf" ]; then log "[启动日志] 无记录（尚未从 Steam 启动过）"; return; fi
  local failed compat
  failed="$(grep -cE 'Mod FAILED to load|frame handler threw an error' "$logf" 2>/dev/null || true)"
  compat="$(grep 'Compatibility:' "$logf" | tail -1 || true)"
  log "[启动日志] $(stat -f '%Sm' -t '%Y-%m-%d %H:%M' "$logf") · $(grep 'mod(s) loaded' "$logf" | tail -1 || echo '未见加载完成') · 错误数=$failed"
  [ -n "$compat" ] && log "[兼容性] $compat"
  if [ "${failed:-0}" -gt 0 ]; then log "[告警] 最近启动日志存在模组加载/帧错误，详见 $logf"; fi
}

# Parse both JSON objects and compare the three identity fields (formatting-independent).
fingerprint_matches() {
  python3 - "$FP_FILE" "$(fingerprint)" <<'PY'
import json,sys
try:
    old=json.load(open(sys.argv[1]))
    cur=json.loads(sys.argv[2])
    keys=("game_version","game_dll_sha256","godotsharp_sha256")
    sys.exit(0 if all(old.get(k)==cur.get(k) for k in keys) else 1)
except Exception:
    sys.exit(1)
PY
}

# ---------- 主流程 ----------
[ -d "$APP" ] || die "未找到游戏：$APP"

case "$MODE" in
  status)
    log "=== 状态检查 ==="
    log "游戏路径: $APP"
    log "当前指纹: $(fingerprint)"
    [ -f "$FP_FILE" ] && log "上次适配: $(cat "$FP_FILE")" || log "上次适配: 无记录"
    health_report
    changed=1
    if [ -f "$FP_FILE" ] && fingerprint_matches; then changed=0; fi
    if integrity; then
      if [ "$changed" = "1" ]; then
        log "[结果] 游戏本体已更新，模组需重新适配：退出游戏后运行 install.command 选 2（或等待守护自动适配）"
      else
        log "[结果] 注入完整、签名有效、游戏指纹匹配（模组可用）"
      fi
    else
      n=$?
      if game_running; then
        log "[结果] 存在 $n 项异常（游戏运行中，日志/设置写入会使 ad-hoc 签名封印暂时失效，退出后会自动恢复）"
      else
        log "[结果] 存在 $n 项异常，请运行 install.command"
      fi
    fi
    ;;
  install)
    log "=== 部署 / 恢复 ==="
    restore_payload
    save_fingerprint
    resign
    log "[完成] 从 Steam 启动游戏（open \"steam://rungameid/3218350\"），按 F8 / F9 验证"
    ;;
  adapt)
    log "=== 游戏更新适配 ==="
    cur="$(fingerprint)"
    old="__none__"
    [ -f "$FP_FILE" ] && old="$(python3 -c 'import json,sys;d=json.load(open(sys.argv[1]));print(json.dumps({k:d.get(k) for k in ("game_version","game_dll_sha256","godotsharp_sha256")},ensure_ascii=False))' "$FP_FILE")"
    log "上次指纹: $old"
    log "当前指纹: $cur"
    restore_payload
    if [ "$cur" != "$old" ]; then
      log "[检测] 游戏本体已变化，开始源码级重编译适配"
      rebuild_from_source
    else
      log "[检测] 游戏本体未变化，无需重编译"
    fi
    save_fingerprint
    resign
    log "[完成] 适配部署成功"
    ;;
  guard)
    # LaunchAgent 调用：恢复注入/签名；检测游戏本体更新，游戏未运行时自动源码级重编译适配
    if game_running; then
      if ! integrity; then
        log "[守护] 检测到异常，但游戏正在运行，跳过自动修复（避免占用 DLL / 签名失败），退出后会自动恢复"
      fi
      if [ -f "$FP_FILE" ] && ! fingerprint_matches; then
        log "[守护] 检测到游戏本体已更新，等待游戏退出后自动适配"
      fi
    else
      changed=1
      if [ -f "$FP_FILE" ] && fingerprint_matches; then changed=0; fi
      if ! integrity; then
        log "[守护] 检测到注入或签名异常，自动恢复"
        restore_payload
        resign
      fi
      if [ "$changed" = "1" ]; then
        log "[守护] 游戏本体已变化，自动执行源码级适配"
        "$0" adapt
      fi
    fi
    ;;
  uninstall)
    log "=== 卸载 Mod ==="
    game_running && die "请先退出游戏"
    rm -f "$CONTENTS/MacOS/override.cfg"
    rm -rf "$LOADER_DIR" "$MODS_DIR"
    resign
    log "[完成] 已移除注入文件并恢复有效签名"
    ;;
  *)
    die "未知模式：$MODE（可用 status|install|adapt|guard|uninstall）"
    ;;
esac
