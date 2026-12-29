# The Microsoft Store version

The release workflow packs the same programs as the download into `Sundial-Store.msix` and tests it on a clean PC: install, first start, update, uninstall. Microsoft signs it after approval, so nobody sees the *"Windows protected your PC"* notice.

What differs, all decided by `Package.IsStore` in [Package.cs](../../src/Sundial.Agent/Package.cs):

- **Asks first:** it records nothing until the user chooses **Apps only** or **Apps and websites**, and AI apps get no answers until that is turned on in Settings.
- **No admin features:** the Store doesn't accept apps that need admin permission for any part, so **Test** doesn't count frames and **Network** has no **Show speeds**.
- **Startup:** Windows starts it at sign-in and lists it in its own settings. The **Startup** page shows other programs' switches but can't change them.
- **Data:** in `%LOCALAPPDATA%\Packages\<package>\LocalCache\Local\Sundial`. Windows deletes it with the app. History from the download is copied in on the first start; while the download is still installed, the Store version doesn't open and says to uninstall it first, because only one of them can record.
- **Updates** come from the Store. A new version waits until Sundial next starts, usually at the next sign-in. Before Windows 11 24H2 the Store may close Sundial to update it, and then it stays closed until it is opened or the next sign-in.

## Sending it in

The name **Sundial: PC Monitor** is reserved in [Partner Center](https://partner.microsoft.com/dashboard/products/9N4R9T916BWP/overview) until the end of March 2027 (plain "Sundial" was taken), and [AppxManifest.xml](AppxManifest.xml) holds its identity.

1. Run the release workflow and upload `Sundial-Store.msix` from its artifact.
2. Privacy policy: `https://github.com/AbdAlrahman-Sec/sundial/blob/main/PRIVACY.md`.
3. Why it uses `runFullTrust`: it is a desktop program that sees which window is in front, reads the PC's sensors and shows an icon by the clock.
