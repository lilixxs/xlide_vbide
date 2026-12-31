using System.Runtime.InteropServices;
using System.Text;

namespace Xlide.Vbe.Shim.SettingsSync;

/// <summary>
/// Protects local connection credentials and remembered encryption passphrases with Windows DPAPI
/// (CurrentUser scope, CRYPTPROTECT_UI_FORBIDDEN) so secrets never touch disk in plaintext.
/// </summary>
internal static class DpapiSecretProtector
{
    private const int CryptProtectUiForbidden = 0x01;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("xlide.settings-sync.dpapi.v1");

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public nint pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        nint pvReserved,
        nint pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut
    );

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        nint ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        nint pvReserved,
        nint pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint LocalFree(nint hMem);

    public static string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
        {
            return string.Empty;
        }

        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var inBlob = AllocBlob(plainBytes);
        var entropyBlob = AllocBlob(Entropy);
        var outBlob = default(DataBlob);

        try
        {
            if (
                !CryptProtectData(
                    ref inBlob,
                    "xlide_vbide",
                    ref entropyBlob,
                    0,
                    0,
                    CryptProtectUiForbidden,
                    out outBlob
                )
            )
            {
                throw new InvalidOperationException(
                    $"Windows DPAPI CryptProtectData failed with error {Marshal.GetLastWin32Error()}."
                );
            }

            var protectedBytes = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, protectedBytes, 0, outBlob.cbData);
            return Convert.ToBase64String(protectedBytes);
        }

        finally
        {
            Array.Clear(plainBytes);
            FreeHGlobalBlob(ref inBlob);
            FreeHGlobalBlob(ref entropyBlob);

            if (outBlob.pbData != 0)
            {
                _ = LocalFree(outBlob.pbData);
            }
        }
    }

    public static string Unprotect(string protectedBase64)
    {
        if (string.IsNullOrWhiteSpace(protectedBase64))
        {
            return string.Empty;
        }

        byte[] protectedBytes;

        try
        {
            protectedBytes = Convert.FromBase64String(protectedBase64);
        }

        catch (FormatException)
        {
            return string.Empty;
        }

        var inBlob = AllocBlob(protectedBytes);
        var entropyBlob = AllocBlob(Entropy);
        var outBlob = default(DataBlob);

        try
        {
            if (!CryptUnprotectData(ref inBlob, 0, ref entropyBlob, 0, 0, CryptProtectUiForbidden, out outBlob))
            {
                return string.Empty;
            }

            var plainBytes = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, plainBytes, 0, outBlob.cbData);

            try
            {
                return Encoding.UTF8.GetString(plainBytes);
            }

            finally
            {
                Array.Clear(plainBytes);
            }
        }

        finally
        {
            FreeHGlobalBlob(ref inBlob);
            FreeHGlobalBlob(ref entropyBlob);

            if (outBlob.pbData != 0)
            {
                _ = LocalFree(outBlob.pbData);
            }
        }
    }

    private static DataBlob AllocBlob(byte[] bytes)
    {
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return new DataBlob
        {
            cbData = bytes.Length,
            pbData = ptr
        };
    }

    private static void FreeHGlobalBlob(ref DataBlob blob)
    {
        if (blob.pbData != 0)
        {
            Marshal.FreeHGlobal(blob.pbData);
            blob.pbData = 0;
            blob.cbData = 0;
        }
    }
}
