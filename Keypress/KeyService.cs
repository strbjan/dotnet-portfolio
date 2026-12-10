using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
namespace Keypress;
internal record Pair(string PublicPem, string Fingerprint, byte[] PrivateDer) : IDisposable
{
    public void Dispose() => CryptographicOperations.ZeroMemory(PrivateDer);
}
internal static class KeyService
{
    internal static Pair Generate(bool rsa, string password)
    {
        if (password.Length < 12 || password.Length > 256)
            throw new ArgumentException("Use a passphrase between 12 and 256 characters.");
        using AsymmetricAlgorithm key = rsa ? RSA.Create(3072) : ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicDer = key.ExportSubjectPublicKeyInfo();
        var publicPem = PemEncoding.WriteString("PUBLIC KEY", publicDer);
        var fingerprint = "SHA256:" + Convert.ToBase64String(SHA256.HashData(publicDer)).TrimEnd('=');
        var encrypted = key.ExportEncryptedPkcs8PrivateKey(password,
            new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000));
        return new(publicPem, fingerprint, encrypted);
    }
    internal static string Export(Pair pair, string destination)
    {
        if (!Directory.Exists(destination)) throw new DirectoryNotFoundException();
        var folder = Path.Combine(destination, "Keypress-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant());
        var privatePath = Path.Combine(folder, "private.pem");
        var publicPath = Path.Combine(folder, "public.pem");
        var madeDir = false;
        var madePrivate = false;
        var madePublic = false;
        try
        {
            if (Directory.Exists(folder) || File.Exists(folder)) throw new IOException("Export already exists.");
            if (OperatingSystem.IsWindows()) CreateWindowsDirectory(folder);
            else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            madeDir = true;
            using (var stream = OpenPrivate(privatePath))
            {
                madePrivate = true;
                var pem = PemEncoding.Write("ENCRYPTED PRIVATE KEY", pair.PrivateDer);
                var bytes = Encoding.ASCII.GetBytes(pem);
                try { stream.Write(bytes); stream.WriteByte(10); }
                finally { CryptographicOperations.ZeroMemory(bytes); Array.Clear(pem); }
            }
            using (var stream = new FileStream(publicPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                madePublic = true;
                stream.Write(Encoding.ASCII.GetBytes(pair.PublicPem + "\n"));
            }
            return folder;
        }
        catch
        {
            if (madePublic) TryCleanup(() => File.Delete(publicPath));
            if (madePrivate) TryCleanup(() => File.Delete(privatePath));
            if (madeDir) TryCleanup(() => Directory.Delete(folder));
            throw;
        }
    }
    private static FileStream OpenPrivate(string path)
    {
        if (OperatingSystem.IsWindows()) return OpenWindowsPrivate(path);
        return new FileStream(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write,
            Share = FileShare.None, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite });
    }
    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier CurrentUser() =>
        WindowsIdentity.GetCurrent().User ?? throw new UnauthorizedAccessException("Could not identify Windows user.");
    [SupportedOSPlatform("windows")]
    private static void CreateWindowsDirectory(string path)
    {
        var user = CurrentUser();
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        security.SetOwner(user);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        FileSystemAclExtensions.Create(new DirectoryInfo(path), security);
    }
    [SupportedOSPlatform("windows")]
    private static FileStream OpenWindowsPrivate(string path)
    {
        var user = CurrentUser();
        var security = new FileSecurity();
        security.SetAccessRuleProtection(true, false);
        security.SetOwner(user);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
        return FileSystemAclExtensions.Create(new FileInfo(path), FileMode.CreateNew, FileSystemRights.FullControl,
            FileShare.None, 4096, FileOptions.None, security);
    }
    private static void TryCleanup(Action cleanup) { try { cleanup(); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
