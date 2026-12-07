using System.Security.Cryptography;

namespace AriaFetch;

internal static class DesktopSecrets
{
    private static byte[] Key(string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "state.key");
        if (!File.Exists(path))
        {
            string temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".key");
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            try
            {
                using (var stream = new FileStream(temp, options)) stream.Write(RandomNumberGenerator.GetBytes(32));
                try { File.Move(temp, path); } catch (IOException) when (File.Exists(path)) { }
            }
            finally { File.Delete(temp); }
        }
        var key = File.ReadAllBytes(path);
        if (key.Length != 32) throw new CryptographicException("Invalid RDM state key");
        return key;
    }

    public static byte[] Protect(string directory, byte[] input, byte[] purpose)
    {
        var result = new byte[28 + input.Length];
        RandomNumberGenerator.Fill(result.AsSpan(0, 12));
        using var aes = new AesGcm(Key(directory), 16);
        aes.Encrypt(result.AsSpan(0, 12), input, result.AsSpan(28), result.AsSpan(12, 16), purpose);
        return result;
    }

    public static byte[] Unprotect(string directory, byte[] input, byte[] purpose)
    {
        if (input.Length < 28) throw new CryptographicException();
        var result = new byte[input.Length - 28];
        using var aes = new AesGcm(Key(directory), 16);
        aes.Decrypt(input.AsSpan(0, 12), input.AsSpan(28), input.AsSpan(12, 16), result, purpose);
        return result;
    }
}
