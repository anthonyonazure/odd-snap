## About Anthony's build

This is Anthony's build of [OddSnap](https://github.com/jasperdevs/odd-snap), the open source screenshot tool by jasperdevs, published from his fork [anthonyonazure/odd-snap](https://github.com/anthonyonazure/odd-snap) under the same GPL-3.0 licence.

What it adds to the upstream version it is based on:

- **Cloud storage:** send any capture to OneDrive (personal or work), SharePoint, Google Drive, Azure Blob Storage, Amazon S3 or an S3 compatible service, Google Cloud Storage, WebDAV, SFTP, or a synced folder. Set them up in Settings, Uploads, Cloud destinations. Dropbox is listed but marked not yet tested. See [docs/cloud-destinations.md](https://github.com/anthonyonazure/odd-snap/blob/main/docs/cloud-destinations.md).
- **Mac app:** the fork also has an OddSnap for Mac, released separately (tags starting with mac-v).

Updates: installs of this build check for updates only in this fork's releases, and install as their own app ("OddSnap (Anthony's build)"), so they never replace an upstream install or get replaced by one.

## How the fork releases (for maintainers)

1. Merge the changes into main and let the checks pass.
2. Tag main as v<upstream version>-anthony.<n>, for example v0.9.1-anthony.1, and push the tag. The upstream version is the one in src/OddSnap/OddSnap.csproj.
3. The Release (Anthony's build) workflow tests, builds x64, arm64 and x86 installers with the Google sign-in secret and this fork as the update source, and creates a draft release.
4. Check the draft, then publish it.

Tags starting with v alone still belong to the upstream project; its release workflow does nothing in a fork.
