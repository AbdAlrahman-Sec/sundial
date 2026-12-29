# The Microsoft Store version

The release workflow packs the same programs as the download into `Sundial-Store.msix` and tests it on a clean PC: install, first start, update, uninstall. Microsoft signs it after approval, so nobody sees the *"Windows protected your PC"* notice.

What differs, all decided by `Package.IsStore` in [Package.cs](../../src/Sundial.Agent/Package.cs):

- **No admin features:** the Store doesn't accept apps that need admin permission for any part, so **Test** doesn't count frames and **Network** has no **Show speeds**.
- **Startup:** Windows starts it at sign-in and lists it in its own settings. The **Startup** page shows other programs' switches but can't change them.
- **Data:** in `%LOCALAPPDATA%\Packages\<package>\LocalCache\Local\Sundial`. Windows deletes it with the app. History from the download is copied in on the first start; uninstall the download first, or both keep starting at sign-in and only one of them counts.
- **Updates** come from the Store. A new version waits until Sundial next starts, usually at the next sign-in. Before Windows 11 24H2 the Store may close Sundial to update it, and then it stays closed until it is opened or the next sign-in.

## Sending it in

1. Open an individual developer account at [storedeveloper.microsoft.com](https://storedeveloper.microsoft.com) and reserve the name.
2. Copy the package name, publisher and publisher display name from Partner Center into [AppxManifest.xml](AppxManifest.xml). Change `CN=Sundial test` in the release workflow to the same publisher.
3. Run the workflow and upload `Sundial-Store.msix` from its artifact.
4. Privacy policy: the address of the main README's *Signing and privacy* section.
5. Why it uses `runFullTrust`: it is a desktop program that sees which window is in front, reads the PC's sensors and shows an icon by the clock.
