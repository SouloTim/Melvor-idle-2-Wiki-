#!/bin/bash
# 双击运行：部署 / 修复 / 游戏更新适配
set -uo pipefail
cd "$(dirname "$0")" || exit 1
echo "=========================================="
echo " Melvor Idle 2 macOS arm64 Mod Pack"
echo "=========================================="
echo "1) 部署 / 恢复（保留设置与备份）"
echo "2) 游戏更新后重新编译适配（需先退出游戏）"
echo "3) 仅检查状态"
echo "4) 安装后台守护（每小时自动检查完整性与签名）"
echo "5) 卸载 Mod"
echo ""
printf '请选择 [1/2/3/4/5，默认 1]: '
read -r choice
case "$choice" in
  2) ./mod_guard.sh adapt ;;
  3) ./mod_guard.sh status ;;
  4)
    PLIST="$HOME/Library/LaunchAgents/com.timsouly.melvor2.modguard.plist"
    mkdir -p "$HOME/Library/LaunchAgents"
    cp "$(dirname "$0")/com.timsouly.melvor2.modguard.plist" "$PLIST"
    launchctl unload "$PLIST" 2>/dev/null || true
    sed -i '' "s|__PACK_DIR__|$(cd "$(dirname "$0")" && pwd)|g" "$PLIST"
    launchctl load "$PLIST"
    echo "已安装后台守护：$PLIST"
    ;;
  5) ./mod_guard.sh uninstall ;;
  *) ./mod_guard.sh install ;;
esac
echo ""
echo "按回车键关闭..."
read -r _
