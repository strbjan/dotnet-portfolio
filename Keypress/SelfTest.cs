using System.Security.Cryptography;
namespace Keypress;
internal static class SelfTest
{
    public static void Run()
    {
        const string password = "fixture-only passphrase 123";
        foreach (var rsa in new[]{ false, true })
        {
            using var pair = KeyService.Generate(rsa,password);
            using AsymmetricAlgorithm key = rsa ? RSA.Create() : ECDsa.Create();
            key.ImportEncryptedPkcs8PrivateKey(password,pair.PrivateDer,out var consumed);
            Assert(consumed == pair.PrivateDer.Length && key.ExportSubjectPublicKeyInfoPem()==pair.PublicPem);
            Assert(pair.Fingerprint=="SHA256:"+Convert.ToBase64String(SHA256.HashData(key.ExportSubjectPublicKeyInfo())).TrimEnd('='));
            try { key.ImportEncryptedPkcs8PrivateKey("incorrect password",pair.PrivateDer,out _); throw new Exception("Wrong passphrase accepted"); }
            catch (CryptographicException) { }
            var root=Directory.CreateTempSubdirectory("keypress-test-");
            try
            {
                var outDir=KeyService.Export(pair, root.FullName);
                var priv=Path.Combine(outDir,"private.pem"); var pub=Path.Combine(outDir,"public.pem");
                Assert(File.ReadAllText(pub).TrimEnd()==pair.PublicPem);
                key.ImportFromEncryptedPem(File.ReadAllText(priv),password);
                Assert(key.ExportSubjectPublicKeyInfoPem()==pair.PublicPem);
                Assert(KeyService.Export(pair,root.FullName)!=outDir && File.Exists(priv));
                if (!OperatingSystem.IsWindows())
                    Assert((File.GetUnixFileMode(priv)&(UnixFileMode.GroupRead|UnixFileMode.GroupWrite|UnixFileMode.OtherRead|UnixFileMode.OtherWrite))==0);
            }
            finally { root.Delete(true); }
        }
        Console.WriteLine("Passed ECDSA/RSA encryption, fingerprint, permissions, and export tests.");
    }
    private static void Assert(bool condition) { if (!condition) throw new Exception("Keypress test failed."); }
}
