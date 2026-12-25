using System;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.Core;
using TaleWorlds.InputSystem;
using TaleWorlds.Library;
using TaleWorlds.ScreenSystem;

namespace MeritMod.UI
{
    /// <summary>
    /// 军务台快捷键（默认 Ctrl+P，可在 MCM「基础功能/军务台」修改）。
    /// 每帧由 MeritModSubModule.OnApplicationTick 调用；只在 MapState / PartyState 且没有任何我方面板打开时生效。
    /// 注意：P 是原生「打开部队」键，原生不检查修饰键，所以 Ctrl+P 可能先触发原生 PartyState。
    /// 因此按下后先等原生 PartyState 稳定，再把 Hub 叠到该界面上；若原生没有弹出，则在短延时后直接开在当前界面。
    /// </summary>
    public static class MeritHubHotkey
    {
        private static string _lastRaw;
        private static InputKey _key;
        private static bool _ctrl, _alt, _shift, _valid;
        private static string _badRaw;
        private static bool _pending;
        private static int _pressedAt;
        private static bool _disabled;

        public static void Tick()
        {
            if (_disabled) return;
            try
            {
                if (Campaign.Current == null) { _pending = false; return; }
                if (MeritHubPanelManager.IsOpen) { _pending = false; return; }
                string raw = "Ctrl+P";
                try { if (global::MeritMod.MeritModSettings.Instance != null) raw = global::MeritMod.MeritModSettings.Instance.HubHotkey ?? ""; } catch { }
                if (raw != _lastRaw) Parse(raw);
                if (!_valid) return;

                bool ctrlDown = Input.IsKeyDown(InputKey.LeftControl) || Input.IsKeyDown(InputKey.RightControl);
                bool altDown = Input.IsKeyDown(InputKey.LeftAlt) || Input.IsKeyDown(InputKey.RightAlt);
                bool shiftDown = Input.IsKeyDown(InputKey.LeftShift) || Input.IsKeyDown(InputKey.RightShift);
                bool modsMatch = ctrlDown == _ctrl && altDown == _alt && shiftDown == _shift;

                if (!_pending && modsMatch && Input.IsKeyPressed(_key)) TryArm();
                if (_pending) TickPending();
            }
            catch (Exception ex)
            {
                _pending = false;
                _disabled = true;
                try { MeritModSubModule.LogError("MeritHubHotkey 每帧检查异常（已停用本次热键，可在 MCM 改键后重载保存）", ex); } catch { }
            }
        }

        private static void Parse(string raw)
        {
            _lastRaw = raw ?? "";
            _valid = false;
            _key = InputKey.Invalid;
            _ctrl = _alt = _shift = false;
            string text = (_lastRaw ?? "").Trim();
            if (text.Length == 0) return;
            try
            {
                var parts = text.Split('+');
                if (parts.Length < 2) return;
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    string m = (parts[i] ?? "").Trim().ToLowerInvariant();
                    if (m == "ctrl" || m == "control") _ctrl = true;
                    else if (m == "alt") _alt = true;
                    else if (m == "shift") _shift = true;
                    else { LogBad("未知修饰键 " + m); return; }
                }
                string k = (parts[parts.Length - 1] ?? "").Trim();
                if (k.Length == 0) { LogBad("缺少主键"); return; }
                string keyName;
                if (k.Length == 1 && k[0] >= '0' && k[0] <= '9') keyName = "D" + k;
                else if (k.Length == 1 && ((k[0] >= 'a' && k[0] <= 'z') || (k[0] >= 'A' && k[0] <= 'Z'))) keyName = k.ToUpperInvariant();
                else if (k.Length >= 2 && (k[0] == 'F' || k[0] == 'f'))
                {
                    int fn;
                    if (!int.TryParse(k.Substring(1), out fn) || fn < 1 || fn > 12) { LogBad("F 键只支持 F1~F12"); return; }
                    keyName = "F" + fn;
                }
                else { LogBad("主键只支持 A-Z / 0-9 / F1-F12"); return; }
                _key = (InputKey)Enum.Parse(typeof(InputKey), keyName, true);
                _valid = true;
            }
            catch (Exception ex)
            {
                LogBad("格式异常：" + ex.Message);
            }
        }

        private static void LogBad(string why)
        {
            _valid = false;
            if (_badRaw == _lastRaw) return;
            _badRaw = _lastRaw;
            try { MeritModSubModule.LogInfo("[军务台] 快捷键设置无效（" + why + "）：「" + _lastRaw + "」；例：Ctrl+P、Alt+H、Ctrl+Shift+F8"); } catch { }
        }

        private static bool BlockedByOverlay()
        {
            try
            {
                if (MeritHubPanelManager.IsOpen || MeritHubPanelManager.HasOpenChild()) return true;
                if (SquireRecruitPrefPanelManager.IsOpen || SquirePickerPanelManager.IsOpen || FormationTodoPanelManager.IsOpen) return true;
                if (InformationManager.IsAnyInquiryActive()) return true;
            }
            catch { }
            return false;
        }

        private static void TryArm()
        {
            if (BlockedByOverlay()) return;
            var state = Game.Current != null && Game.Current.GameStateManager != null ? Game.Current.GameStateManager.ActiveState : null;
            if (!(state is MapState) && !(state is PartyState)) return;
            if (state is PartyState && PartyScreenSession.IsOpen)
            {
                OpenNow();
                return;
            }
            _pending = true;
            _pressedAt = Environment.TickCount;
        }

        private static void TickPending()
        {
            if (BlockedByOverlay()) { _pending = false; return; }
            var state = Game.Current != null && Game.Current.GameStateManager != null ? Game.Current.GameStateManager.ActiveState : null;
            int elapsed = Environment.TickCount - _pressedAt;
            if (elapsed < 0) elapsed = 0;
            // 等 Ctrl+P 可能触发的原生 PartyState 稳定，然后叠 Hub 在它上面（关闭 Hub 会回到该原生界面）。
            if (state is PartyState && PartyScreenSession.IsOpen) { OpenNow(); return; }
            if (state is PartyState) { if (elapsed >= 650) OpenNow(); return; }
            if (state is MapState && elapsed >= 320) { OpenNow(); return; }
            if (elapsed > 1600)
            {
                _pending = false;
                try { MeritModSubModule.LogInfo("[军务台] 热键等待界面稳定超时，已取消打开"); } catch { }
            }
        }

        private static void OpenNow()
        {
            _pending = false;
            TryOpen();
        }

        private static void TryOpen()
        {
            try
            {
                MeritHubPanelManager.Open();
                MeritModSubModule.LogInfo("[军务台] 快捷键打开军务台（" + _lastRaw + "）");
            }
            catch (Exception ex) { MeritModSubModule.LogError("MeritHubHotkey.OpenNow异常", ex); }
        }
    }
}
