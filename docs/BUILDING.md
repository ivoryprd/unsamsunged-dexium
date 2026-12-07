# Building Dexium

## Any OS: tests and compile check

You need the .NET 9 SDK.

```bash
dotnet test tests/Dexium.Core.Tests
```

```bash
dotnet build src/Dexium
```

The second command compiles the Windows app against the Windows SDK projections
(`Microsoft.Windows.SDK.NET.Ref` with UWP XAML). It catches API mistakes but doesn't produce an
installable package. The project sets `EnableWindowsTargeting` automatically off Windows.

## Windows: the installable MSIX

Requirements:
- Windows 10 2004+ or Windows 11.
- Visual Studio 2022 17.12 or later with the **Universal Windows Platform development**
  workload and the .NET 9 SDK. Newer Visual Studio versions work too.

From a *Developer PowerShell for VS*:

```powershell
msbuild src/Dexium/Dexium.csproj /restore /p:Configuration=Release /p:Platform=x64 /p:RuntimeIdentifier=win-x64 /p:GenerateAppxPackageOnBuild=true /p:AppxPackageDir=artifacts\ /p:UapAppxPackageBuildMode=SideloadOnly
```

Alternatively, open `Dexium.sln` in Visual Studio, set **Dexium** as the startup project,
choose x64, and press F5. Visual Studio deploys the app in developer mode, with no signing needed.

## Installing a built package

MSIX packages must be signed before Windows will install them. For personal use:

1. Turn on **Developer Mode** (Settings → System → For developers).
2. Create a self-signed certificate whose subject matches the manifest's publisher (`CN=Dexium`):
   ```powershell
   New-SelfSignedCertificate -Type Custom -Subject "CN=Dexium" -KeyUsage DigitalSignature -FriendlyName "Dexium dev" -CertStoreLocation "Cert:\CurrentUser\My" -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3", "2.5.29.19={text}")
   ```
3. Export it to a `.pfx`, then sign the package (`signtool` ships with the Windows SDK):
   ```powershell
   signtool sign /fd SHA256 /a /f dexium.pfx /p <password> artifacts\Dexium_*.msix
   ```
4. Import the certificate into **Local Machine → Trusted People**, then double-click the
   `.msix` or run `Add-AppxPackage`.

To skip signing, register the unpackaged layout in Developer Mode instead:
`Add-AppxPackage -Register <build output>\AppX\AppxManifest.xml`.

## CI

`.github/workflows/build.yml` runs the unit tests and the compile check on Linux. It then
builds unsigned x64 and arm64 MSIX packages on `windows-latest` and uploads them as artifacts.
