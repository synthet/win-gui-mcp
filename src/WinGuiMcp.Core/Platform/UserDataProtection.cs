using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace WinGuiMcp.Platform;

/// <summary>
/// Encrypts data with a key of the current Windows account (DPAPI). Another account, or the same file on another PC, cannot
/// read it. Programs of the same account can.
/// </summary>
internal static partial class UserDataProtection
{
    private const int UiForbidden = 0x1;

    /// <exception cref="CryptographicException">Windows could not encrypt it, for example without a loaded user profile.</exception>
    public static byte[] Protect(byte[] data) => Run(data, protect: true);

    /// <exception cref="CryptographicException">Damaged, or encrypted for another account.</exception>
    public static byte[] Unprotect(byte[] data) => Run(data, protect: false);

    private static unsafe byte[] Run(byte[] data, bool protect)
    {
        fixed (byte* start = data)
        {
            var input = new Blob { Size = data.Length, Data = (nint)start };
            var done = protect
                ? CryptProtectData(ref input, null, 0, 0, 0, UiForbidden, out var output)
                : CryptUnprotectData(ref input, 0, 0, 0, 0, UiForbidden, out output);
            if (!done)
                throw new CryptographicException(new Win32Exception(Marshal.GetLastPInvokeError()).Message);
            try
            {
                return new ReadOnlySpan<byte>((void*)output.Data, output.Size).ToArray();
            }
            finally
            {
                if (!protect) CryptographicOperations.ZeroMemory(new Span<byte>((void*)output.Data, output.Size));
                LocalFree(output.Data);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public int Size;
        public nint Data;
    }

    [LibraryImport("crypt32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectData(ref Blob input, string? description, nint entropy, nint reserved, nint prompt, int flags, out Blob output);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(ref Blob input, nint description, nint entropy, nint reserved, nint prompt, int flags, out Blob output);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);
}
