using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Nexus.Services
{
    /// <summary>
    /// Bridges managed .NET code with the uncrackable x64 Native AOT binary (NexusCoreNative.dll).
    /// Native code contains NO intermediate language (IL) and cannot be decompiled by dnSpy/ILSpy.
    /// </summary>
    internal static class NativeBridge
    {
        private const string NativeDll = "NexusCoreNative.dll";

        [DllImport(NativeDll, EntryPoint = "NativePing", CallingConvention = CallingConvention.Cdecl)]
        private static extern int NativePing();

        [DllImport(NativeDll, EntryPoint = "NativeGetHWID", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr NativeGetHWID();

        [DllImport(NativeDll, EntryPoint = "NativeComputeLicenseToken", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr NativeComputeLicenseToken(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string licenseXml,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string expectedHwid);

        [DllImport(NativeDll, EntryPoint = "NativeEncrypt", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr NativeEncrypt(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string plainText,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string key);

        [DllImport(NativeDll, EntryPoint = "NativeDecrypt", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr NativeDecrypt(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string cipherText,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string key);

        [DllImport(NativeDll, EntryPoint = "NativeFreeMemory", CallingConvention = CallingConvention.Cdecl)]
        private static extern void NativeFreeMemory(IntPtr ptr);

        // Win32 Kernel32 Anti-Debug APIs
        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsDebuggerPresent();

        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CheckRemoteDebuggerPresent(IntPtr hProcess, [MarshalAs(UnmanagedType.Bool)] ref bool isDebuggerPresent);

        private static bool? _isNativeAvailable;

        public static bool IsNativeCoreAvailable
        {
            get
            {
                if (!_isNativeAvailable.HasValue)
                {
                    try
                    {
                        _isNativeAvailable = NativePing() == 2026;
                    }
                    catch
                    {
                        _isNativeAvailable = false;
                    }
                }
                return _isNativeAvailable.Value;
            }
        }

        public static string? GetHWID()
        {
            try
            {
                if (!IsNativeCoreAvailable) return null;

                IntPtr ptr = NativeGetHWID();
                if (ptr == IntPtr.Zero) return null;

                string? hwid = Marshal.PtrToStringAnsi(ptr);
                NativeFreeMemory(ptr);
                return hwid;
            }
            catch
            {
                return null;
            }
        }

        public static string? ComputeToken(string licenseXml, string hwid)
        {
            try
            {
                if (!IsNativeCoreAvailable) return null;

                IntPtr ptr = NativeComputeLicenseToken(licenseXml, hwid);
                if (ptr == IntPtr.Zero) return null;

                string? token = Marshal.PtrToStringAnsi(ptr);
                NativeFreeMemory(ptr);
                return token;
            }
            catch
            {
                return null;
            }
        }

        public static string? Encrypt(string plainText, string key)
        {
            try
            {
                if (!IsNativeCoreAvailable) return null;

                IntPtr ptr = NativeEncrypt(plainText, key);
                if (ptr == IntPtr.Zero) return null;

                string? result = Marshal.PtrToStringAnsi(ptr);
                NativeFreeMemory(ptr);
                return result;
            }
            catch
            {
                return null;
            }
        }

        public static string? Decrypt(string cipherText, string key)
        {
            try
            {
                if (!IsNativeCoreAvailable) return null;

                IntPtr ptr = NativeDecrypt(cipherText, key);
                if (ptr == IntPtr.Zero) return null;

                string? result = Marshal.PtrToStringAnsi(ptr);
                NativeFreeMemory(ptr);
                return result;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Detects active managed or native debuggers (dnSpy, x64dbg, CheatEngine, Visual Studio attach).
        /// </summary>
        public static bool IsDebuggerDetected()
        {
            try
            {
                // 1. Managed CLR check
                if (Debugger.IsAttached) return true;

                // 2. Win32 PEB IsDebuggerPresent check
                if (IsDebuggerPresent()) return true;

                // 3. Win32 Kernel CheckRemoteDebuggerPresent check
                bool remoteDebugger = false;
                if (CheckRemoteDebuggerPresent(Process.GetCurrentProcess().Handle, ref remoteDebugger) && remoteDebugger)
                    return true;
            }
            catch { }

            return false;
        }
    }
}
