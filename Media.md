# Media library

Use the local HTTPS proxy and `docker compose --profile full up --build` with the existing local configuration. The full stack includes ClamAV. For API-only development use the scan profile. Keep TCP 3310 internal. Media__ClamHost points to scanner. Allow time to download signature updates. Until the daemon returns a clean INSTREAM verdict, no file can be downloaded. Retry quarantined items after the scanner becomes ready. A rejected file must be replaced.

The existing --migrate-directory command applies the media migrations using ConnectionStrings__Postgres. Originals and variants are private PostgreSQL bytea rows with cascading cleanup. This choice keeps the 12 MiB limit and transaction boundaries explicit. Include the media schema in encrypted backups. The SeaweedFS sandbox remains unused by this adapter. Protect temporary ASP.NET multipart buffers, database volumes and Data Protection keys. Disable logging of media query strings, headers, file names and bodies at every proxy.

Sign in and visit /me/files for personal documents or /admin/media/assets for public media. Public uploads need credit and images also need alt text. Editors, administrators and owners need MFA. Clients and developers may manage their own project uploads, and project managers may manage team files. All require a current project grant. Paid and release files have separate product-scoped access. Product managers need an explicit product grant. Consumers require a matching unexpired entitlement in media.Entitlements. Purchasing and provisioning are separate tasks. No client can self-grant access.

POST /v1/media/upload uses a multipart file, kind, optional scope UUID, and JSON metadata with folder, tags, alt, credit and optional UTC expires. Use X-CSRF. The browser uses XMLHttpRequest for upload progress. PNG and JPEG previews are re-encoded. Originals, including PDF, MP4 and ZIP releases, are attachments. Video processing and caption interfaces have no live providers configured.

Links expire in two minutes. The URL fragment is passed to /v1/media/content in X-Media-Link. Rights, ownership and grants are rechecked. All media responses must bypass shared caches. Public files can be shared. Never put private originals into the web public folder.

Use IAssetReferences to attach and detach resource IDs. Foreign keys prevent deletion of referenced files. Run `docker compose run --rm api --cleanup-media` for maintenance after backup. It removes unreferenced rejected or quarantined uploads older than seven days and unreferenced files detached more than seven days ago. Never-attached ready assets are retained. Deletion is permanent. No automatic task is scheduled.

Rollback requires a media backup before reverting the application. Only on disposable databases run `dotnet tool run dotnet-ef database update 0 --project Modules/Media/Infrastructure` before reverting. This drops all media tables and content.
