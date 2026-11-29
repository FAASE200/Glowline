# Signing the Android APK

Android only installs an update over an app when both APKs are signed with the
**same key**. Release builds must therefore always use the Glowline release key,
never the Android debug key (which is created per computer).

- The key is a PKCS12 keystore with the alias `glowline` (CN=Glowline, O=fSS).
  It is **not** in this repository (`*.keystore` and `*.jks` are ignored).
- Keep at least two copies of the keystore and its password in different places
  (for example a password manager and an offline drive). **If the key is lost,
  nobody can update the app: users would have to uninstall it first.**
- Certificate SHA-256 (public, to check an APK):
  `4A:D3:44:32:E1:27:FC:93:DB:10:31:04:B6:42:F6:AC:E4:47:EF:40:97:F2:66:C9:E8:27:8B:C7:35:8C:55:A6`

## Build a signed APK

```powershell
$env:GLOWLINE_KEY_PASSWORD = '<password>'
dotnet publish Glowline.Android/Glowline.Android.csproj -c Release -f net10.0-android `
  -p:GlowlineKeystore=C:\path\to\glowline-release.keystore
```

## Check an APK

```powershell
apksigner verify --verbose --print-certs Glowline-<version>-android.apk
```

The signer must be `CN=Glowline, O=fSS, C=CL` with the SHA-256 above. `CN=Android Debug`
means it was signed with the debug key and must not be published.

## Note about APKs built before this key

APKs up to 0.9.41 were signed with the Android debug key. A phone that has one of
them has to uninstall it before the first APK signed with the release key can be
installed.
