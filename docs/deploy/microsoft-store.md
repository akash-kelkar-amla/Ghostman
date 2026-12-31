# Publishing Ghostman to the Microsoft Store

How the `.msix` package gets into the Store. Why it is built this way: [ADR 0097](../adr/0097-microsoft-store-msix-package.md).

## Once
1. Register as a developer at <https://developer.microsoft.com/microsoft-store/register> (free). Choose a company account if
   the publisher name reads as a business.
2. In Partner Center, create an app of type MSIX and reserve the name **Ghostman**. If it is taken, reserve another name and
   put it in both `DisplayName` places in `packaging/windows/AppxManifest.xml`.
3. Open **Product identity** and copy the three values into GitHub: *Settings > Secrets and variables > Actions > Variables*.
   Copy them exactly; they are case-sensitive.

   | Variable | Partner Center value |
   |---|---|
   | `STORE_IDENTITY_NAME` | Package/Identity/Name |
   | `STORE_PUBLISHER` | Package/Identity/Publisher (starts with `CN=`) |
   | `STORE_PUBLISHER_NAME` | Package/Properties/PublisherDisplayName |

## Every release
1. Push the `vX.Y.Z` tag. `release.yml` adds two workflow artifacts, `store-win-x64` and `store-win-arm64`. They are not
   part of the GitHub release, because users cannot install them until the Store has signed them.
2. Download both, unzip them, and upload the two `.msix` files to one submission.
3. Submit. The Store signs the packages and updates everyone who installed from it.

## First submission
- **Restricted capabilities.** Partner Center asks why each one is needed:
  - `runFullTrust`: Ghostman is a desktop application.
  - `unvirtualizedResources`: Ghostman shares its data in `%APPDATA%\Ghostman` with the version installed from GitHub, and
    starts command-line tools the user has installed, which keep their own settings in `AppData`. Redirecting those files
    would split the user's data in two and delete it on uninstall.

  If Microsoft refuses the second one, do not just remove it: see the fallback in ADR 0097.
- **Privacy policy.** Required for desktop apps. Use the server's `/legal/privacy` page.
- **Description.** Disclose the optional AI features and that they use a provider or tool the user sets up. Policy 11.16 also
  asks for a way to report inappropriate AI content; check that this is covered before submitting.
- Policies change, so read the current [Store policies](https://learn.microsoft.com/windows/apps/publish/store-policies) first.

## Testing a package
`packaging/windows/build-msix.ps1` without the identity values builds a test package. On a clean Windows 11 machine, as an
administrator, `qa/tools/verify-msix.ps1 -Package <file>` installs it, opens it with existing data and uninstalls it. The
**Cross-Platform QA** workflow does the same on GitHub.
