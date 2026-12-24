using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace FocusTray.Core
{
    internal sealed class HotkeyManager
    {
        public const int HotkeyId = 0x4654; // 'FT'

        private IntPtr _messageHwnd;
        private SynchronizationContext _uiContext;
        private bool _registered;

        public void Attach(IntPtr messageHwnd, SynchronizationContext uiContext)
        {
            _messageHwnd = messageHwnd;
            _uiContext = uiContext;
        }

        public bool TryRegister(uint mods, uint vk, out string error)
        {
            string localErr = null;
            bool ok = false;
            RunOnUiThreadSync(() => ok = TryRegisterDirect(mods, vk, out localErr));
            error = localErr;
            return ok;
        }

        public string Update(uint oldMods, uint oldVk, uint newMods, uint newVk)
        {
            string err = null;
            RunOnUiThreadSync(() =>
            {
                UnregisterDirect();
                if (!TryRegisterDirect(newMods, newVk, out err))
                {
                    string ignore;
                    TryRegisterDirect(oldMods, oldVk, out ignore);
                }
            });
            return err;
        }

        public void Unregister()
        {
            RunOnUiThreadSync(UnregisterDirect);
        }

        public void RunOnUiThreadSync(Action action)
        {
            if (_uiContext != null && SynchronizationContext.Current != _uiContext)
            {
                _uiContext.Send(_ => action(), null);
            }
            else
            {
                action();
            }
        }

        private bool TryRegisterDirect(uint mods, uint vk, out string error)
        {
            error = null;
            if (_messageHwnd == IntPtr.Zero)
            {
                error = "Window handle not ready";
                return false;
            }

            if (NativeMethods.RegisterHotKey(_messageHwnd, HotkeyId, mods | NativeMethods.MOD_NOREPEAT, vk))
            {
                _registered = true;
                return true;
            }

            int errCode = Marshal.GetLastWin32Error();
            error = errCode == NativeMethods.ERROR_HOTKEY_ALREADY_REGISTERED
                ? "Shortcut in use by another app — choose another"
                : "Could not register shortcut (error " + errCode + ")";
            return false;
        }

        private void UnregisterDirect()
        {
            if (_registered && _messageHwnd != IntPtr.Zero)
            {
                NativeMethods.UnregisterHotKey(_messageHwnd, HotkeyId);
                _registered = false;
            }
        }
    }
}
