# Cloud destinations

OddSnap can send any capture (screenshot, scrolling capture, recording, GIF) to your own cloud
storage. Add destinations in **Settings → Uploads** (on Windows, **Settings → Uploads → Images**),
as many as you like, including two accounts of the same kind. Each destination has:

- a **name**, shown on the capture card (Mac) or the preview's cloud button (Windows);
- a **folder** inside the storage (a `/` makes subfolders, which are made when missing);
- a **file name pattern** using the save name's tokens (`{name}` `{year}` `{month}` `{day}`
  `{hour}` `{min}` `{sec}` `{rand}` `{w}` `{h}` `{process}`), for example `{year}/{month}/{name}`;
  blank keeps the capture's own name;
- the **link** put on the clipboard: a **shareable** link anyone can open, a **private** link that
  opens only for you, or **no link**;
- **Send every capture here**, which uploads each capture on its own.

**Test** writes a small file, makes its link the way uploads will (and opens a shareable one with
no sign-in to prove it works), then removes the file.

Passwords, keys and sign-ins live only in the macOS Keychain or the Windows Credential Manager.
`destinations.json` (beside `settings.json`) holds no secrets. A failed upload never touches the
capture on disk; the card or the upload panel says why and offers **Retry**.

## Storage types

| Type | Signs in with | Shareable link | Notes |
| --- | --- | --- | --- |
| OneDrive (personal) | Browser (Microsoft account) | Anyone with the link | Large files go in an upload session. |
| OneDrive for Business | Browser (work or school account) | Anyone, or your organisation when anyone links are off | Uses the same built-in Microsoft app as personal OneDrive. |
| SharePoint | Browser (work or school account) | As above | Site address plus the document library's name. |
| Google Drive | Browser (Google account) | Anyone with the link | OddSnap sees only the files and folders it makes. |
| Dropbox (not yet tested) | Browser (Dropbox account) | Dropbox shared link | Not yet proven with a real Dropbox account; until OddSnap has a Dropbox app, it needs your own app key under Advanced. Settings mark it "not yet tested". |
| Azure Blob Storage | Connection string, account name and key, or a container SAS URL | Read-only SAS link (1 to 365 days), or a public address | A SAS-only connection needs a public address for shareable links. |
| Amazon S3 and compatible | Access key ID and secret | Signed link (up to 7 days), or a public address | Presets for AWS, Google Cloud Storage (HMAC) and MinIO; any other S3 compatible service (Cloudflare R2, Backblaze B2, Wasabi and so on) by its address, not yet proven with a real upload. |
| Google Cloud Storage | Service account key (JSON) | Signed link (up to 7 days), or a public address | |
| WebDAV (Nextcloud, ownCloud) | User name and (app) password | Nextcloud or ownCloud public share, or a public address | |
| SFTP | Password or private key | Needs a public address | The first Test shows the server's fingerprint and asks before trusting it. |
| Folder | Nothing | Needs a public address | iCloud Drive, a Dropbox or OneDrive folder, a network share. |

Plain `http://` addresses are refused except for this computer (`localhost`, `127.0.0.1`), so a
local test server works and nothing crosses a network unencrypted.

## Apps the browser sign-ins use

Each browser sign-in uses the authorization code flow with PKCE and a one-time address on this
computer (`http://localhost`). A destination can name its own app under **Advanced** (App ID, and
a client secret where the service insists on one), so a different build or person can use their
own registration without rebuilding OddSnap. Environment variables override the built-in IDs:
`ODDSNAP_ONEDRIVE_CLIENT_ID`, `ODDSNAP_MICROSOFT_WORK_CLIENT_ID`, `ODDSNAP_GOOGLE_CLIENT_ID`,
`ODDSNAP_DROPBOX_CLIENT_ID`, `ODDSNAP_BOX_CLIENT_ID`.

- **Microsoft (personal and work or school accounts):** one built-in app, a public client open to
  personal accounts and work accounts in any organisation, redirect `http://localhost`. Personal
  OneDrive asks for `Files.ReadWrite`, `User.Read`, `offline_access`; OneDrive for Business and
  SharePoint ask for `Files.ReadWrite.All`, `Sites.ReadWrite.All`, `User.Read`, `offline_access`.
  People can grant those for themselves, unless their organisation lets users consent only to
  verified publishers; then an administrator consents once, or the destination names its own app.
- **Google:** a "Desktop app" OAuth client in a Google Cloud project with the Drive API enabled,
  scope `drive.file`, consent screen published (In production) so sign-ins don't expire after 7
  days. Its client ID is built in. Google insists on the client secret it issues to desktop apps
  (while documenting that an installed app can't keep it confidential), so official releases carry
  it from the release workflows' `ODDSNAP_GOOGLE_CLIENT_SECRET` secret at build time
  (`Directory.Build.targets`); it is never in the repository. A build without it builds and runs
  the same, and Google sign-in says plainly that this build doesn't include it. Setting
  `ODDSNAP_GOOGLE_CLIENT_SECRET` when building (or running) a private build supplies it, and a
  destination can instead name its own Google app's ID and secret under Advanced.
- **Dropbox (not yet registered or tested):** an app with "Allow public clients (PKCE)" on, redirect URIs
  `http://localhost:53682`, `http://localhost:53683` and `http://localhost:53684`, and scopes
  `account_info.read`, `files.metadata.read`, `files.content.write`, `sharing.read`, `sharing.write`.
- **Box:** not offered. An adapter exists (Box insists on a client secret, so it would need its own
  app's ID and secret), but it was never proven with a real upload, so the Add menu leaves it out
  (`Offered = false` in the catalog).

## Scripted checks

Both apps accept switches for scripted checks:

- `--destination-import FILE`: add connections from a JSON file of
  `{"connection": {...}, "secrets": {...}}` entries (secrets go to the Keychain or Credential
  Manager), then delete the file. FILE can be a named pipe on Windows (`\\.\pipe\NAME`) or a FIFO
  on the Mac, so secrets for a check never touch the disk.
- `--destination-test NAME` and `--upload FILE --to NAME`: run a Test, or upload a file.
- `--destination-signin NAME`: run the browser sign-in for a connection. Mac only: `--destination-remove NAME`.
- Windows only: several tests and uploads in one launch, and `--exit-after-destinations`.

`src/OddSnap.Mac.Tests/DestinationIntegrationTests.cs` runs real uploads against any connections
named in `ODDSNAP_IT_DESTINATIONS` (local stand-ins such as MinIO, Azurite, fake-gcs-server and
rclone's WebDAV and SFTP servers, or real accounts) and is skipped otherwise. Browser sign-ins
with no saved sign-in run first.

On a test computer with no browser signed in to the service, set `ODDSNAP_SIGNIN_URL_FILE` to a
file name: the app or check writes the sign-in page's address there instead of opening a browser
(it holds nothing secret). Open it in a browser that is signed in, on a computer whose
`localhost` port forwards to the test computer's.

## For developers

The shared layer is `src/OddSnap/Services/Destinations/`: one adapter per storage type
(`Adapters/`), the browser sign-in (`OAuth/`), the catalog that lists each type's fields, and the
uploader that names files, retries, renews sign-ins and makes links. The Windows app compiles it
directly and the Mac app links it. Adding a type means one adapter and one catalog entry; the
settings screens are built from the catalog.
