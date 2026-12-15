# Keypress

A desktop app for creating a public and private key pair **offline**, built in C#/.NET 10 with Avalonia. Use it when your tooling expects public PEM and encrypted PKCS#8 private PEM files. This is not an SSH key generator: the OpenSSH key format is different.

1. Choose ECDSA P-256 or RSA 3072 and enter a unique passphrase of at least 12 characters.
2. Generate a pair. The app shows only the public key and its SHA-256 fingerprint.
3. Copy the public key, or export the pair to a new folder. Back up the passphrase separately. Do not share the private file.

| Property | Choice |
|---|---|
| Key generation | .NET system cryptography APIs |
| Public file | SubjectPublicKeyInfo PEM |
| Private file | Encrypted PKCS#8 PEM, PBES2 / PBKDF2-HMAC-SHA-256 (600,000 iterations) / AES-256-CBC |
| Fingerprint | Base64 SHA-256 of the public SubjectPublicKeyInfo DER |
| File handling | New folder and exclusive file creation. Private file mode 0600 on macOS, owner-only ACL on Windows. Use a local filesystem, not a synced folder or a filesystem that lacks these permissions. |

No network requests, telemetry, account, private clipboard, or plaintext private key file. The privileged local user, backup tooling, or malware with equivalent access is outside this app's protection. Managed passphrase strings are not guaranteed to be erased from RAM. This is a portfolio preview and has not been independently audited.

## Download the preview

- [macOS Apple Silicon ZIP](https://github.com/strbjan/dotnet-portfolio/releases/download/keypress-v0.1.0/Keypress-osx-arm64.zip)
- [Windows x64 ZIP](https://github.com/strbjan/dotnet-portfolio/releases/download/keypress-v0.1.0/Keypress-win-x64.zip)
- [SHA-256 checksums](https://github.com/strbjan/dotnet-portfolio/releases/download/keypress-v0.1.0/SHA256SUMS.txt)

## Run or build

Install .NET 10 SDK. From this folder, run `dotnet run` or `dotnet run -- --self-test`. The latter tests encryption, wrong-passphrase rejection, identity, repeat-safe export and Unix permissions using only disposable keys. `bash build-release.sh osx-arm64 win-x64` builds ZIP archives. Mac packaging uses Apple command-line tools; cross-publishing is not a substitute for testing on Windows. The ZIP preview for macOS is ad-hoc signed, not notarized. The Windows preview is not Authenticode-signed.
