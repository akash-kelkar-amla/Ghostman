# Over-engineering review, 24 December 2026

## Outcome (31 December 2026)

**All 192 items are done** on branch `feature/over-engineering-cleanup`, in 191 commits: one per item, except that item 180 was already covered by the commit for item 38. The tables and the appendix name the commit of each item.

- **Size:** 265 files changed, 2,864 lines added and 9,488 removed (6,624 fewer). In `src` alone, 5,141 fewer.
- **Tests:** the full run passed 2,819 of 2,821 tests and all 92 PostgreSQL store tests. The two failures were tests that needed updating for items 160 and 167; their classes passed when run again, but the full run was not repeated.
- **Done in part:** item 149 (the macOS icon script is unchanged, because the simpler version is unproven) and item 167 (the Enter and Esc key handlers stay in code).
- **Still open:** six of the eight likely bugs, marked in that section.

Behaviour that changed:

- **Server routes:** only `/v1/...` is served, so a monitor that polls `/status` must use `/v1/status` (item 26).
- **`sharing.json`:** a copy in the Ghostman folder takes effect (item 125).
- **Server `--days`:** a value that is not a number stops the command (item 124).
- **OAuth 2.0:** authorization-code grants say they are not supported (item 15).
- **Team roles:** fixed role tables replace Casbin, see ADR 0098 (item 102).
- **Duplicated collections:** a copy starts with a clean sync state (item 154).
- **Linux packages:** the build fails when the icon cannot be converted (item 149).

The rest is the review as written. Its line numbers refer to commit `28aa2aa`.

## The review

24 December 2026. Branch dev, commit 28aa2aa. Nothing in the code was changed at that point.

**192 changes could remove about 6,500 lines:** about 5,000 in source and tooling and 1,500 in tests. Start with the unused code, mainly items 1, 3, 10, 20 and 50 (about 1,490 lines, little risk). The likely sync bug listed near the end matters more to users than any clean-up.

- **Scope:** unnecessary complexity only. The likely bugs near the end were found along the way.
- **How it was made:** nine reviewers raised 214 findings, and each was then checked against the code. 5 were wrong, 5 were left out as too risky and 12 were duplicates.
- **How far it was tested:** only item 1 was built in full; the app compiles without those files. Parts of items 5, 7, 42, 68, 96 and a few others were tried in small programs. The rest were checked by reading, so build and test each fix.
- **Line counts:** tests are included and many are estimates. A few items overlap, so expect slightly less than the total.
- **Appendix:** gives the full replacement, side effects and other affected files for each item.

### How to read the list

| **Type** | **Meaning**                                              |
|----------|----------------------------------------------------------|
| delete   | Unused code. Nothing replaces it.                        |
| stdlib   | Hand-written code that .NET already provides.            |
| native   | Code the platform, toolkit or build tools already cover. |
| reuse    | The same thing already exists elsewhere in the repo.     |
| yagni    | A layer, option or parameter nobody needs.               |
| shrink   | Same behaviour in fewer lines.                           |

Paths are shortened: Core, Server, Presentation and Desktop are the projects under src. The appendix has the full paths.

## The list

### 50 lines or more

| **No.** | **Where** | **Type** | **What to cut, and what replaces it** | **Note** | **Lines** | **Commit** |
|----|----|----|----|----|----|----|
| 1 | Desktop/TeamsDialog.axaml:L1 | delete | Four dialogs nothing opens (Teams, Settings, Environment, ParentSettings). Point three tests at the views. |  | 938 | `c88ac0e` |
| 2 | Core/Ai/GeminiClient.cs:L1 | reuse | Second copy of the AI client, plus its fallbacks in the view models. Use IAiClient. | Changes behaviour or setup: docs and batch tests use the selected provider; Update ADR 0093 | 715 | `8405bdb` |
| 3 | tests/Presentation.Tests/MvvmEquivalenceTests.cs:L21 | delete | Tests of the MVVM toolkit itself, not Ghostman. |  | 366 | `3a65c01` |
| 4 | tests/Core.Tests/SendRequestTests.cs:L11 | reuse | About 30 stub HTTP handlers. One shared StubHandler. |  | 190 | `4586cea` |
| 5 | Core/Models/AuthDef.cs:L141 | shrink | JSON converter lists about 60 properties twice. Loop over them, and add a test that pins their order. |  | 130 | `417086e` |
| 6 | Desktop/KeyValueGrid.cs:L126 | shrink | Header and rows built separately per grid kind. One column string per kind. |  | 120 | `edecbd0` |
| 7 | Ghostman.sln:L1 | native | Generated build matrix. dotnet sln migrate to .slnx. | Changes behaviour or setup: needs a recent IDE | 113 | `bd3524c` |
| 8 | Desktop/DeleteCollectionDialog.cs:L1 | reuse | Rebuilds TextPromptDialog. Extend Ask. |  | 108 | `3ad84cf` |
| 9 | Presentation/IWorkspacePrompts.cs:L1 | yagni | Prompt layer over delegates that already exist. Set the delegates directly. | Update ADR 0082 | 106 | `388b523` |
| 10 | Presentation/RequestEditorViewModel.cs:L572 | delete | Form file picker that can never open. KeyValueGrid has the real one. |  | 104 | `3b7cee8` |
| 11 | Core/Ai/DocumentationGenerator.cs:L96 | shrink | Same generate loop four times. One StepAsync. |  | 95 | `6793878` |
| 12 | tests/Core.Tests/ServerHardeningTests.cs:L16 | reuse | Test server start-up written about 24 times. One helper. |  | 95 | `ae7fbe3` |
| 13 | tests/Presentation.Tests/BulkEditTests.cs:L95 | shrink | Six near-identical tests. One \[Theory\]. |  | 83 | `d9990cd` |
| 14 | tests/Presentation.Tests/SharingViewModelTests.cs:L35 | reuse | 14 copies of an in-memory store. Existing MemStore. |  | 72 | `b61b632` |
| 15 | Core/Http/OAuth2TokenClient.cs:L44 | delete | Half-built browser sign-in. Show a "not supported yet" message. | Changes behaviour or setup | 72 | `2d5b4f0` |
| 16 | tests/Desktop.Tests/CollectionsTreeTests.cs:L25 | reuse | Copied Shown, Click and Named. Move to TestShell. |  | 64 | `b4b219d` |
| 17 | Presentation/CollectionOrganizer.cs:L76 | shrink | TryDrop repeats checks CanDrop already made. Call it once. |  | 61 | `2710643` |
| 18 | Desktop/AvaloniaWorkspacePrompts.cs:L20 | shrink | Near-identical file pickers. One PickFile and one PickSave. |  | 60 | `c4c9a7d` |
| 19 | tools/make-icon.ps1:L1 | delete | One-off script whose output is committed. |  | 59 | `fab5d36` |
| 20 | Presentation/CollectionsViewModel.cs:L187 | delete | Selection flags left from removed menus. |  | 53 | `0ccff2d` |
| 21 | Core/Ai/AiProviderFactory.cs:L15 | shrink | Nine arguments per provider, mostly defaults. Default parameters. |  | 52 | `59b7fdb` |
| 22 | tests/Core.Tests/AiTestGeneratorTests.cs:L24 | reuse | Five copies of a reply builder. One shared. |  | 52 | `cea5f45` |
| 23 | Presentation/TabsViewModel.cs:L73 | shrink | Eight Open methods with the same steps. One OpenOrAdd. |  | 50 | `da414b6` |

### 25 to 49 lines

| **No.** | **Where** | **Type** | **What to cut, and what replaces it** | **Note** | **Lines** | **Commit** |
|----|----|----|----|----|----|----|
| 24 | Presentation/RequestEditorViewModel.cs:L652 | native | Hand-made cancel and busy flags. AsyncRelayCommand. |  | 48 | `06a2a71` |
| 25 | Core/Http/BulkEdit.cs:L7 | shrink | Hand-expanded join and split loops. LINQ. |  | 48 | `74c0a10` |
| 26 | Server/ServerApp.cs:L389 | delete | Unversioned copies of every route. Keep /v1. | Changes behaviour or setup: old URLs give 404, including /status | 48 | `4961274` |
| 27 | Desktop/AiTestRunnerView.axaml:L138 | shrink | Row templates repeated in two runner views. Shared templates. | Changes behaviour or setup: also fixes blank console lines | 48 | `8155206` |
| 28 | Core/Sharing/WorkspaceSync.cs:L29 | shrink | Four hand-written list walks. Existing AllItems(). |  | 46 | `fc627cf` |
| 29 | tests/Core.Tests/CanarySecretTests.cs:L123 | shrink | Eight identical secret checks. One AssertNoCanary. |  | 46 | `a1cdb80` |
| 30 | Desktop/ResponseConverters.cs:L9 | delete | Unused StatusBrushConverter. | Update ADR 0061, 0014 | 45 | `82bff56` |
| 31 | tests/Desktop.Tests/PackageIsolationTests.cs:L46 | shrink | Same test twice, plus a redundant check. One \[Theory\]. |  | 44 | `8a6b6e9` |
| 32 | tests/Core.Tests/CollectionSyncTests.cs:L80 | shrink | new FakeServer() opens 44 tests. One field per class. |  | 41 | `dfb9250` |
| 33 | Core/Scripting/CollectionRunner.cs:L88 | shrink | Cancel block repeated three times. ThrowIfCancellationRequested. |  | 40 | `bfce18b` |
| 34 | Desktop/ResponseConverters.cs:L44 | native | Four full converter classes. FuncValueConverter. |  | 40 | `738c7e0` |
| 35 | Core/Http/QueryParams.cs:L68 | shrink | Manual row tracking when the URL changes. Find and reuse by key. |  | 40 | `b40f306` |
| 36 | Core/Http/AuthSigner.cs:L312 | shrink | Long string building for Hawk and AWS. Interpolation and one header query. |  | 40 | `5436eae` |
| 37 | tests/Presentation.Tests/SharingViewModelTests.cs:L690 | shrink | 20-line set-up three times. One helper. |  | 37 | `ddea99e` |
| 38 | tests/Core.Tests/SharingHttpTests.cs:L779 | reuse | MemoryLoggerProvider written three times. One. |  | 36 | `56289f3` |
| 39 | Presentation/ConflictResolutionViewModel.cs:L126 | shrink | Two mirrored restore branches. Pick the version, restore once. |  | 35 | `f56f674` |
| 40 | Presentation/EnvironmentsViewModel.cs:L14 | delete | Leftover aliases and add box. |  | 35 | `460ba83` |
| 41 | Core/Security/TokenScanner.cs:L102 | shrink | Token kind lookup written four times. One Describe. |  | 33 | `c83f461` |
| 42 | Core/Models/AuthDef.cs:L16 | native | Separate backing field per property. C# 14 field. |  | 33 | `603febb` |
| 43 | Core/Ai/TestSuiteGenerator.cs:L39 | delete | Folder and collection methods only tests call. |  | 32 | `2e63b84` |
| 44 | Presentation/RequestEditorViewModel.cs:L265 | shrink | Bulk edit written twice. \[ObservableProperty\] and one helper. |  | 32 | `16f3d43` |
| 45 | Presentation/VariablesViewModel.cs:L90 | delete | ScriptNames, used by no editor. |  | 31 | `f2f3722` |
| 46 | Desktop/CodeEditor.cs:L421 | reuse | Copy of the variable tooltip. VariableTextBox's version. |  | 30 | `7ff17de` |
| 47 | Core/Ai/CliAgentProvider.cs:L101 | shrink | Arguments added one by one. Collection expressions. |  | 29 | `98a3db4` |
| 48 | Server/PgSharedStore.cs:L770 | shrink | Account deletion removes the same rows twice. One statement. Run the PostgreSQL tests. |  | 29 | `f09538c` |
| 49 | Desktop/RequestWorkspaceView.axaml:L981 | shrink | Gemini logo pasted four times. One resource. | Changes behaviour or setup: slightly larger | 29 | `8269e89` |
| 50 | Presentation/TabsViewModel.cs:L104 | delete | Four Close… methods never called. |  | 28 | `50dd1f6` |
| 51 | Core/Mock/MockServer.cs:L54 | delete | Second request log. The view model keeps the real one. |  | 27 | `45f4fba` |
| 52 | Desktop/BracketHighlightRenderer.cs:L57 | shrink | Mirrored bracket scans. One loop with a direction. |  | 27 | `0cfb393` |
| 53 | Core/Ai/DocumentationComposer.cs:L40 | shrink | Placeholder block written three times. One line each. |  | 26 | `9bd1b54` |
| 54 | Core/Mock/MockServer.cs:L8 | shrink | Unread members and a duplicate hit record. Remove. | Update ADR 0081 | 25 | `e782176` |
| 55 | Core/Postman/PostmanExporter.cs:L114 | shrink | Own copy of WriteField. Reuse it. |  | 25 | `cb80411` |

### 15 to 24 lines

| **No.** | **Where** | **Type** | **What to cut, and what replaces it** | **Note** | **Lines** | **Commit** |
|----|----|----|----|----|----|----|
| 56 | Desktop/Automation/UiDriverServer.cs:L178 | shrink | Six routes with the same steps. One Act\<T\>. |  | 24 | `527e34e` |
| 57 | Presentation/CollectionRunnerViewModel.cs:L131 | native | 24 commands wired by hand. \[RelayCommand\]. |  | 24 | `e202e4a` |
| 58 | Presentation/SharingViewModel.cs:L218 | shrink | Long retry delay code. Math.Min(60, 5 \<\< n). |  | 24 | `be03c9f` |
| 59 | Core/Sharing/ISharingClient.cs:L45 | yagni | Custom equality only a test uses. Plain record. |  | 24 | `6c367dd` |
| 60 | Core/Models/Collection.cs:L131 | reuse | Hashing written twice. Snapshot().ContentHash(). Pin the hashes in a test first. |  | 24 | `54b4a0a` |
| 61 | tests/Presentation.Tests/CollectionsDeleteConfirmationTests.cs:L45 | shrink | Two tests repeat the theory below. InlineData. |  | 24 | `e7ea465` |
| 62 | Presentation/CollectionsViewModel.cs:L393 | delete | Add box no view has. |  | 24 | `0248d5d` |
| 63 | Desktop/MainWindow.Layout.cs:L90 | native | Finds ten controls by name. Generated fields. |  | 24 | `67ae904` |
| 64 | tests/Presentation.Tests/TeamsViewModelTests.cs:L10 | reuse | Four fake sign-ins. One per project. |  | 23 | `71b080e` |
| 65 | Presentation/MainViewModel.cs:L136 | native | About 22 hand-wired commands. \[RelayCommand\]. |  | 23 | `0f2eda0` |
| 66 | Core/Ai/IAiProvider.cs:L16 | yagni | Four interface members nobody reads. Keep CompleteAsync. | Update ADR 0093 | 22 | `ee3af9f` |
| 67 | Presentation/RequestEditorViewModel.cs:L354 | yagni | Collection setter only tests use. GetCollection. |  | 22 | `b9ee73a` |
| 68 | Core/Http/RequestBuilder.cs:L96 | shrink | Hand-written percent encoding. Regex plus Uri.EscapeDataString. |  | 22 | `0c83cc0` |
| 69 | Server/SharedStore.cs:L489 | shrink | User lookup repeated in Snapshot. One local function. |  | 22 | `cc465de` |
| 70 | Desktop/SettingsView.axaml:L38 | shrink | List styles declared in two views. Move to Styles.axaml. |  | 22 | `57e366c` |
| 71 | Desktop/MainWindow.axaml:L5 | delete | Empty resources, an unused style and namespaces, two dead methods. |  | 22 | `c6d8266` |
| 72 | Desktop/Automation/UiAutomationDriver.cs:L521 | stdlib | Lists keys Enum.TryParse already resolves. Keep the exceptions. |  | 21 | `ab749cc` |
| 73 | Core/Security/TokenScanner.cs:L252 | yagni | Two unused Scan overloads. About 128 in total if ADR 0057 is amended. |  | 20 | `05e02c7` |
| 74 | Presentation/CollectionsViewModel.cs:L207 | delete | Alias AskConfirmDeleteCollection and its test. | Update ADR 0038 | 20 | `e8a1759` |
| 75 | Core/Ghostman.Core.csproj:L1 | native | Same three settings in seven projects. Directory.Build.props. |  | 20 | `2b585cb` |
| 76 | Desktop/VariableTextBox.cs:L268 | delete | MissingAt, used only by tests. Move one assertion to TipFor. |  | 19 | `3f8a278` |
| 77 | Core/Http/JsonTreeNode.cs:L17 | shrink | Three properties written in full. A Set helper. |  | 19 | `77074b6` |
| 78 | Server/LegalPages.cs:L14 | shrink | Repeated nav and heading branches. One of each. |  | 19 | `b4dff18` |
| 79 | Server/PgSharedStore.cs:L432 | delete | GetAudit, never called. |  | 19 | `e65194f` |
| 80 | Core/Ai/IAiClient.cs:L82 | delete | GenerateTestsAsync only forwards. | Update ADR 0093 | 18 | `3645bec` |
| 81 | Core/Mock/MockMatcher.cs:L100 | delete | Parameter nobody passes, and a header rescan. |  | 18 | `65c7395` |
| 82 | Desktop/BracketHighlightRenderer.cs:L109 | reuse | Theme brush lookup in three classes. SpanColorizer.ResolveBrush. |  | 18 | `9db9d4d` |
| 83 | Presentation/CollectionsViewModel.cs:L148 | shrink | Both branches do the same thing. OwnerOf. |  | 18 | `0216292` |
| 84 | Presentation/SaveRequestViewModel.cs:L67 | shrink | CanSave repeats Validate. Drop it. |  | 18 | `7257db8` |
| 85 | Core/Http/BodyHighlighter.cs:L49 | reuse | Copy of JsonHighlighter.AddStringParts. Call that. |  | 18 | `13d5efc` |
| 86 | Desktop/MessageDialog.cs:L19 | shrink | Two constructors with the same set-up. One, plus Add. |  | 18 | `72120b7` |
| 87 | Desktop/DialogWindow.cs:L1 | shrink | Background set in every dialog, and extra Esc handling. Set it once. |  | 18 | `e43c746` |
| 88 | Core/Ai/AiProviderFactory.cs:L162 | shrink | Three near-identical constructor calls. One case. |  | 17 | `5d95fbf` |
| 89 | Desktop/Automation/UiAutomationDriver.cs:L97 | shrink | Same press logic for three controls. Press\<T\>. |  | 17 | `9e8d7c0` |
| 90 | Core/Grpc/GrpcCaller.cs:L28 | yagni | InvokeAsync, used only by tests. Test helper. | Update ADR 0080 | 17 | `850f0d1` |
| 91 | Core/Http/RequestExecutor.cs:L363 | shrink | FormatHeaders loop. string.Join. |  | 17 | `44655e9` |
| 92 | Core/Grpc/DynamicProtoCodec.cs:L179 | shrink | Number cases .NET already handles. double.TryParse. |  | 17 | `45a9542` |
| 93 | Server/PgSharedStore.cs:L422 | shrink | 15 callers fetch a user ID just for Audit. An overload taking User. |  | 17 | `ec38021` |
| 94 | Server/SharedStore.cs:L42 | native | Five hand-written Copy methods. Records and with. |  | 17 | `48d1392` |
| 95 | Core/Mock/MockMatcher.cs:L204 | reuse | Splits the query string by hand. QueryParams. |  | 16 | `3d303e0` |
| 96 | Core/Http/AuthSigner.cs:L108 | stdlib | Own percent encoder and hex. Uri.EscapeDataString, Convert.ToHexStringLower. Keep null safe with ?? "". |  | 16 | `b27dc6c` |
| 97 | Desktop/AuthEditor.cs:L238 | reuse | Second copy of auth type names. RequestEditorViewModel.AuthTypeName. |  | 15 | `869fb87` |
| 98 | Presentation/VariablesViewModel.cs:L37 | delete | Two unbound flags and GlobalVars. Bind Globals. |  | 15 | `cf95249` |
| 99 | Presentation/GraphQLViewModel.cs:L304 | reuse | Tree flattening written twice. ResponseViewModel.SyncRows. |  | 15 | `abe4c91` |
| 100 | Presentation/RequestTabViewModel.cs:L209 | shrink | Four handlers that only call RaiseTitle. One. |  | 15 | `c17375c` |
| 101 | Core/Http/ResponseFile.cs:L15 | delete | Write is test-only, WriteText has one caller. Use the injected file system. |  | 15 | `c5c3213` |
| 102 | Server/TeamRbac.cs:L1 | stdlib | Second Casbin enforcer. Reuse the first. Replacing Casbin saves about 190 and a dependency, but needs a new ADR to replace 0074. |  | 15 | `664db9c` |

### 10 to 14 lines

| **No.** | **Where** | **Type** | **What to cut, and what replaces it** | **Note** | **Lines** | **Commit** |
|----|----|----|----|----|----|----|
| 103 | Desktop/SpanColorizer.cs:L22 | shrink | Backing fields and range checks covered later. Auto-properties. |  | 14 | `6709e64` |
| 104 | Presentation/TeamsViewModel.cs:L260 | reuse | Own copy of the sign-in guard. SignInHereAsync. |  | 14 | `8d9017d` |
| 105 | Core/Sharing/HttpSharingClient.cs:L79 | reuse | Scope calls copy the collection calls. One private helper per call. |  | 14 | `fe568ba` |
| 106 | Core/Storage/JsonAppDataStore.cs:L34 | stdlib | Ask-once key cache, written twice. Lazy\<T\>. |  | 14 | `8cf519e` |
| 107 | Core/Http/AuthSigner.cs:L440 | reuse | Splits key=value pairs again. QueryParams.Parse. |  | 14 | `58b6200` |
| 108 | Presentation/VariablesViewModel.cs:L71 | reuse | Watches a name change another view model already watches. Its event. |  | 13 | `5450857` |
| 109 | Presentation/GeminiViewModel.cs:L85 | delete | HasApiKey in three view models, and two flags behind it. |  | 13 | `82ddebb` |
| 110 | Server/ServerApp.cs:L513 | delete | /push, a second route for /changes. | Changes behaviour or setup: 404 | 13 | `c35267a` |
| 111 | Desktop/SettingsView.axaml:L76 | shrink | Row styles declared twice. One shared copy. |  | 13 | `0c62637` |
| 112 | Core/Http/JsonTreeBuilder.cs:L35 | shrink | Object and array branches do the same work. One. |  | 12 | `b38854a` |
| 113 | Core/Grpc/GrpcCaller.cs:L134 | shrink | Constructor only copies arguments. Primary constructor. |  | 12 | `13e2b3b` |
| 114 | Server/StoreRules.cs:L196 | shrink | Role rules written in both stores. Two shared methods. |  | 12 | `e23152b` |
| 115 | Server/Program.cs:L40 | shrink | Backup and restore blocks are twins. One. |  | 12 | `f087b97` |
| 116 | packaging/windows/ghostman.iss:L5 | yagni | Defaults every caller overrides. Remove. | Changes behaviour or setup: missing values fail the build | 12 | `ace0e33` |
| 117 | Core/Ai/IAiProvider.cs:L35 | yagni | IAiProviderFactory has one implementation and no fake. Use the class. |  | 11 | `d1790e9` |
| 118 | Desktop/Automation/UiAutomationDriver.cs:L236 | delete | KeyStep.Text branch that never runs. |  | 11 | `89435b0` |
| 119 | Desktop/CodeEditor.cs:L501 | delete | GetRectFromCharacterIndex, no caller. |  | 11 | `03f98c3` |
| 120 | Presentation/AiTestRunnerViewModel.cs:L11 | reuse | Copy of RunnerRequestItem. Extend that one. |  | 11 | `b1026d4` |
| 121 | Core/Http/OAuth2TokenClient.cs:L26 | yagni | Service only forwards to a static class. Merge them. |  | 11 | `af0ce40` |
| 122 | Core/Http/RequestBuilder.cs:L145 | shrink | Header checks as index loops. All and ContainsAny. |  | 11 | `4813302` |
| 123 | Server/ServerApp.cs:L586 | shrink | Four nested ifs for one value. One condition. |  | 11 | `2ce9ba7` |
| 124 | Server/Program.cs:L98 | native | --days parsed by hand twice. Configuration binder. | Changes behaviour or setup: a bad number is an error | 11 | `e339409` |
| 125 | Desktop/appsettings.json:L1 | delete | Repeats the built-in hosted values. | Changes behaviour or setup: a user's sharing.json starts to work, as documented | 10 | `a79bf07` |
| 126 | Presentation/TeamsViewModel.cs:L318 | delete | UpdateMemberRoleAsync, never called. |  | 10 | `0f15e02` |
| 127 | Presentation/TeamsViewModel.cs:L414 | delete | Pre-check the loop below makes redundant. |  | 10 | `d60f6c5` |
| 128 | Core/Sharing/WorkspaceSync.cs:L309 | shrink | Same pair of lines five times. Local Add. |  | 10 | `18240b9` |
| 129 | Core/Http/RequestExecutor.cs:L388 | shrink | Separate UTF-8 path. StreamReader handles it. |  | 10 | `dff500e` |
| 130 | Server/SharedStore.cs:L447 | shrink | Load and write logic written twice. One Write with a path. |  | 10 | `23f16ff` |
| 131 | Server/PgSharedStore.cs:L622 | native | Empties 11 tables one by one. Foreign keys cascade. |  | 10 | `c5d4412` |
| 132 | Server/ServerApp.cs:L95 | yagni | Three Build parameters nobody passes. Read configuration. |  | 10 | `737d02b` |

### Under 10 lines

| **No.** | **Where** | **Type** | **What to cut, and what replaces it** | **Note** | **Lines** | **Commit** |
|----|----|----|----|----|----|----|
| 133 | Core/Ai/DocumentationGenerator.cs:L227 | reuse | Second way to list requests. CollectionRunner.CollectRequests. | Changes behaviour or setup: order only | 9 | `f6a8ff3` |
| 134 | Core/Ai/IAiProvider.cs:L11 | yagni | Model never given a value. Remove. | Update ADR 0093 | 9 | `3c6950c` |
| 135 | Desktop/TreeDragDrop.cs:L138 | native | Walks up the tree by hand. FindAncestorOfType. |  | 9 | `dc4aa2c` |
| 136 | Presentation/VariablesViewModel.cs:L146 | shrink | Raises 13 names one by one. OnPropertyChanged(""). |  | 9 | `a36914e` |
| 137 | Presentation/TeamsViewModel.cs:L393 | shrink | Spelled-out null handling. ?.. |  | 9 | `0c45fb5` |
| 138 | Presentation/GrpcViewModel.cs:L282 | native | Hand-written SetStreamOpen. \[ObservableProperty\]. |  | 9 | `2816798` |
| 139 | Presentation/ResponseViewModel.cs:L160 | delete | Three flags nothing reads. | Update ADR 0061 | 9 | `d49fff2` |
| 140 | Server/PgSharedStore.cs:L554 | stdlib | Groups lists by hand. ToLookup. |  | 9 | `d6cb226` |
| 141 | Desktop/SidebarView.axaml.cs:L244 | native | Shows empty states from code. Bindings. |  | 9 | `7f30b1b` |
| 142 | Presentation/GeminiViewModel.cs:L199 | reuse | Repeats the CLI path lookup. ResolveExecutablePath. |  | 8 | `4dc7bc1` |
| 143 | Desktop/AuthEditor.cs:L222 | shrink | Two label factories differing by a margin. One. |  | 8 | `0b4941c` |
| 144 | Desktop/VariablesGrid.cs:L101 | reuse | Copy of KeyValueGrid.Ruled. Share it. |  | 8 | `6b3bd47` |
| 145 | Presentation/TeamsViewModel.cs:L142 | delete | ActiveTeam, never read by the app. |  | 8 | `7e09c96` |
| 146 | Core/Storage/SafeMove.cs:L11 | shrink | Same retry loop three times. One Retry. |  | 8 | `9131bad` |
| 147 | Presentation/MainViewModel.cs:L419 | shrink | Four methods that only forward. Call the target. |  | 8 | `344e242` |
| 148 | Presentation/MainViewModel.cs:L326 | delete | PaneLayoutToggleGlyph and GeminiModels. | Update ADR 0039 | 8 | `91874b4` |
| 149 | packaging/linux/build-appimage.sh:L29 | delete | Guards that ship a blank icon. Linux scripts only. | Changes behaviour or setup: build fails instead | 8 | `85eebee` |
| 150 | Core/Scripting/IterationDataParser.cs:L69 | reuse | Repeats ScriptContextBridge.JsonText. Call it. |  | 7 | `f7683ea` |
| 151 | Desktop/Shell.cs:L54 | yagni | BrowserHandlerLease. Dispose in RequestExecutor. |  | 7 | `98c17d1` |
| 152 | Presentation/TeamsViewModel.cs:L33 | delete | Notifications raised twice. |  | 7 | `cf3f264` |
| 153 | Server/StoreRules.cs:L61 | reuse | Copy of IsTombstone. Core's version. |  | 7 | `722a182` |
| 154 | Core/Models/Collection.cs:L182 | delete | Collection.ResetIdentity, never called. Or call it from Duplicate(), which fixes a bug below. |  | 7 | `efd6558` |
| 155 | Core/Http/CodeGenerator.cs:L150 | shrink | Two body branches. One. |  | 7 | `460cd4e` |
| 156 | Core/Scripting/ScriptRunner.cs:L92 | shrink | Module names listed twice. ToDictionary. |  | 6 | `c55b374` |
| 157 | Core/Scripting/ScriptRunner.cs:L112 | delete | Second module cache. |  | 6 | `afbb04d` |
| 158 | Core/Ai/CliAgentProvider.cs:L21 | yagni | Timeout and default command never vary. Use the constants. |  | 6 | `8adf889` |
| 159 | Desktop/Automation/UiAutomationDriver.cs:L67 | reuse | GetState is Find with hidden controls. Call Find. |  | 6 | `7d862e0` |
| 160 | Desktop/Themes/Dark.axaml:L18 | delete | Unused InactiveSelectionBrush in six themes. |  | 6 | `cd000a5` |
| 161 | Core/Sharing/SyncEngine.cs:L94 | shrink | Two guards around lists already emptied. Drop the guards only. |  | 6 | `6dbfe8b` |
| 162 | Core/Sharing/WorkspaceSync.cs:L250 | shrink | Separate globals branch. ApplyRemoteItem does it. |  | 6 | `ced6249` |
| 163 | Core/Grpc/GrpcSchema.cs:L131 | shrink | State dictionary for import loops. HashSet. |  | 6 | `8a5d896` |
| 164 | Server/SharedStore.cs:L781 | stdlib | Two sorts to pick an owner. MinBy. |  | 6 | `8273a6e` |
| 165 | Server/SharedStore.cs:L364 | delete | EffectiveAccess only drops a value. Call the other method. |  | 6 | `807e757` |
| 166 | Server/ServerApp.cs:L302 | delete | Two response headers no client reads. |  | 6 | `c3ed738` |
| 167 | Desktop/RequestWorkspaceView.axaml.cs:L34 | native | Toggles button visibility in code. Binding; leave the key handling. |  | 6 | `630363a` |
| 168 | Desktop/TreeDragDrop.cs:L130 | yagni | Handles a tree setup the app never has. One line. |  | 5 | `a322c97` |
| 169 | Presentation/AiTestRunnerViewModel.cs:L339 | reuse | Repeats ClearResults(). Call it. |  | 5 | `c246dbc` |
| 170 | Presentation/GeminiViewModel.cs:L299 | shrink | Provider label built three times. One property. |  | 5 | `b5efac2` |
| 171 | Presentation/CollectionRunnerViewModel.cs:L46 | delete | Four unused one-line properties. |  | 5 | `bb5bad5` |
| 172 | Core/Sharing/HttpSharingClient.cs:L73 | shrink | Header tested twice, Retry-After parsed twice. Once each. |  | 5 | `aa5b438` |
| 173 | Core/Updates/UpdateChecker.cs:L124 | yagni | Release notes and date never read. Drop them. |  | 5 | `683bcdc` |
| 174 | Core/Sharing/HttpSharingClient.cs:L121 | shrink | Two invite overloads. One default parameter. |  | 5 | `242e4d2` |
| 175 | Core/Http/BodyFormatter.cs:L14 | stdlib | Regex changes indent width. JsonSerializerOptions.IndentSize. |  | 5 | `f8bcf19` |
| 176 | Server/ServerApp.cs:L44 | shrink | Five returns for one boolean. One expression. |  | 5 | `67c773a` |
| 177 | Core/Ghostman.Core.csproj:L27 | native | Six scripts listed one by one. \*.js. |  | 5 | `fe7d08e` |
| 178 | qa/tools/verify-real-window.ps1:L18 | delete | Branch for one old report folder. |  | 5 | `644457a` |
| 179 | Presentation/EnvironmentsViewModel.cs:L158 | reuse | Copy of AskAsync. Share it. |  | 4 | `1522aaf` |
| 180 | tests/Core.Tests/SharingHttpTests.cs:L761 | delete | Debugging leftover. Do this before 38. |  | 4 | `56289f3` |
| 181 | Presentation/GraphQLViewModel.cs:L102 | native | Hand-written property. \[ObservableProperty\]. |  | 4 | `67119c7` |
| 182 | Core/Http/AuthSigner.cs:L73 | reuse | Same expression as CanonicalAwsQuery. Call it. |  | 4 | `b22ad5b` |
| 183 | Core/GraphQL/GraphQLValidator.cs:L34 | stdlib | Parse, clone, dispose. JsonElement.Parse. |  | 4 | `10201f0` |
| 184 | Server/StoreRules.cs:L82 | shrink | Same test five times. Local As\<T\>. |  | 4 | `68583cb` |
| 185 | Desktop/SettingsView.axaml.cs:L29 | native | Layout picker synced by hand. SelectedIndex binding. |  | 4 | `b36d6d3` |
| 186 | Presentation/SharingViewModel.cs:L43 | shrink | Constructor that forwards nulls. Default parameter. |  | 3 | `27d138b` |
| 187 | Presentation/SharingMembershipViewModel.cs:L25 | shrink | Disconnect wrapper and moving field. Inline them. |  | 3 | `01a9320` |
| 188 | Core/Scripting/ScriptContextBridge.cs:L30 | delete | \_totalRequests always equals \_nextRequestId. |  | 2 | `64053b9` |
| 189 | Presentation/SharingViewModel.cs:L95 | delete | Data and Store, never read. |  | 2 | `a6f6b0a` |
| 190 | Presentation/UpdatesViewModel.cs:L15 | yagni | Unused parameters and a redundant catch. Remove. |  | 2 | `9950796` |
| 191 | Presentation/MainViewModel.cs:L298 | yagni | Event whose only listener calls back. Tabs.OpenSettings(). |  | 2 | `57fd122` |
| 192 | Desktop/SidebarView.axaml.cs:L269 | shrink | Unused parameter and a needless Clear. |  | 2 | `9b82960` |

## Left out on purpose

- **Wrong (5):**
  - .NET's CSV reader drops blank lines inside quoted values.
  - A simpler HTTP client cache would keep NTLM passwords in plain text.
  - Reusing SemVer would stop the minimum-version check for values like "2".
  - The server service registrations are required by AGENTS.md.
  - The sync simulator guard is needed (see the sync bug below).
- **Too risky for the gain (5):**
  - Refreshing all AI settings at once could overwrite the saved model.
  - Rebuilding ParentSettingsView with bindings loses undo history.
  - Swapping the Base64 decoder makes sign-in token reading stricter.
  - Binding the email settings would stop the server on a blank value.
  - Moving template buttons to command bindings could throw in Teams.

## Likely bugs found along the way

These are separate from the list. I checked them by reading the code; only the sync one has a failing run.

- **Sync:** deleting an item after its first upload's reply was lost and a conflict was left open can leave it on the server but not on that device. The simulator skips this case, so the tests stay green. **Still open.**
- **Duplicating a synced collection:** the copy keeps the old revision number, so the server should refuse it. **Fixed by item 154 (`efd6558`).**
- **Account export and delete:** nothing in the desktop app is connected to either one. **Still open.**
- **AI provider:** folder docs and batch tests always use Gemini, even when another provider is selected. Item 2 fixes this. **Fixed by item 2 (`8405bdb`).**
- **OAuth 2.0 tokens:** the active environment isn't passed, so its {{variables}} aren't filled in. **Still open.**
- **Error banners:** DangerBrush is used in four views but never defined, so they lose their error colour. **Still open.**
- **Large responses:** the warning before saving one over 2 MB never appears. **Still open.**
- **Terms of service:** the limits say 1 MB, 100 MB and 10 GB, but the server defaults are 5 MB, 50 MB and 1 GB. **Still open.**

## Appendix: details for each item

The checker's correction comes from the second check. Where it differs from the replacement text, follow the correction.

### 1. src/Ghostman.Desktop/Views/TeamsDialog.axaml, lines 1-350

**Done in:** `c88ac0e`

**What:** Four dialogs nothing in the app can open any more: TeamsDialog, SettingsDialog, EnvironmentDialog and ParentSettingsDialog.

**Replace with:** nothing

**Checker's note:** Line counts add up to 933 and only three tests construct any of the four (two SettingsDialog, one ParentSettingsDialog). Also fix the comments at EnvironmentsView.cs:29 and SettingsView.axaml.cs:7, and the EnvironmentDialog mention in qa/CHARTER.md:69.

**Also touches:** src/Ghostman.Desktop/Views/TeamsDialog.axaml.cs:1-40, src/Ghostman.Desktop/Views/SettingsDialog.axaml:1-232, src/Ghostman.Desktop/Views/SettingsDialog.axaml.cs:1-31, src/Ghostman.Desktop/Views/EnvironmentDialog.cs:1-106, src/Ghostman.Desktop/Views/ParentSettingsDialog.cs:1-174, src/Ghostman.Desktop/Views/SettingsView.axaml.cs:7 (comment), src/Ghostman.Desktop/Views/EnvironmentsView.cs:29 (comment), tests/Ghostman.Desktop.Tests/UpdateUiTests.cs:13-53, tests/Ghostman.Desktop.Tests/CollectionsTreeTests.cs:531-576, qa/CHARTER.md:69, handover.md:233-237

### 2. src/Ghostman.Core/Ai/GeminiClient.cs, lines 1-721

**Done in:** `8405bdb`

**What:** Finish the provider migration: delete IGeminiClient and GeminiClient, a second full copy of the prompts, redaction, schema, retry loop and seven AI tasks that AiClient, AiPrompts and GeminiProvider already hold.

**Replace with:** IAiClient/AiClient (src/Ghostman.Core/Ai/IAiClient.cs). DocumentationGenerator, TestSuiteGenerator, DocumentationViewModel, AiTestRunnerViewModel, GeminiViewModel and MainViewModel take IAiClient plus RequestSettings instead of IGeminiClient, apiKey and model. Move about 95 lines: GeneratedRequest, ParseGeneratedRequest and StripCodeFences into AiPrompts (replacing its two forwarding wrappers at 256 and 258); ExtractOutputText, DefaultModel, DefaultEndpoint and SupportedModels into GeminiProvider; the legacy settings.GeminiApiKey read into AiProviderFactory.ResolveApiKey. Keep the up-front missing-key check in both batch view models, done through the factory and only when the active provider needs a key.

**Checker's correction:** Core is right: only the four generate methods are called live, and both copies match. Also needed: MainViewModel and GeminiViewModel fall back to 'new GeminiClient()' when built without a client (about 50 test constructions), so give them a default AiClient; amend AGENTS.md, handover.md and ADR 0093. The total is an estimate, not compiled.

**What changes:** Folder, collection and batch-test generation use the selected provider instead of always Gemini, and some error texts change.

**Also touches:** src/Ghostman.Core/Ai/AiPrompts.cs:256, src/Ghostman.Core/Ai/GeminiProvider.cs:21, src/Ghostman.Core/Ai/AiProviderFactory.cs:131, src/Ghostman.Core/Ai/DocumentationGenerator.cs:31, src/Ghostman.Core/Ai/TestSuiteGenerator.cs:32, src/Ghostman.Core/Models/RequestSettings.cs:33, src/Ghostman.Presentation/ViewModels/MainViewModel.cs:694, src/Ghostman.Presentation/ViewModels/GeminiViewModel.cs:288, src/Ghostman.Presentation/ViewModels/DocumentationViewModel.cs:142, src/Ghostman.Presentation/ViewModels/AiTestRunnerViewModel.cs:265, src/Ghostman.Desktop/Shell.cs:121, tests/Ghostman.Desktop.Tests/MainWindowShellTests.cs:339

### 3. tests/Ghostman.Presentation.Tests/MvvmEquivalenceTests.cs, lines 21-659

**Done in:** `3a65c01`

**What:** The facts that test CommunityToolkit.Mvvm itself, or test-local classes, rather than Ghostman code: lines 21-112 (Behavior1_RelayCommand\_\* x8 and CreateSafeCommand), 175-256 (Behavior2_AsyncRelayCommand\_\* x3 and the reflection helper NotifyCanExecuteChanged), 303-368 (Behavior3_AsyncRelayCommand\_\* x2), 526-659 (TestObservable, Behavior5_ObservableObject, Status, Filter and IsHeadersBulkEdit change-only facts).

**Replace with:** nothing

**Checker's note:** The 366 lines are exact once the section headers at 21-23 and 175-177 stay; the class doc needs a matching edit. The guards that stay on real view models are the three command-guard facts, SendCommand in flight and faulted, cancel, dirty tracking, and Tabs/Environments Selected (Environments.Selected is a generated \[ObservableProperty\], so the generated equality guard is still tested).

**What changes:** A toolkit change to a bare AsyncRelayCommand (custom canExecute, NotifyCanExecuteChanged, synchronous throw) would no longer have its own test.

### 4. tests/Ghostman.Core.Tests/SendRequestTests.cs, lines 11-28

**Done in:** `4586cea`

**What:** A stub HttpMessageHandler is written again in about 30 places. Most return a fixed or computed response and some record requests or bodies.

**Replace with:** One StubHandler in tests/Ghostman.Core.Tests (about 18 lines), linked into Presentation.Tests like TestAuth.cs: constructor takes Func\<HttpRequestMessage, CancellationToken, Task\<HttpResponseMessage\>\>, plus overloads for a sync func and for (status, body); it exposes Sent and Bodies. SendRequestTests' StubHandler already has the first two constructors and is the one to promote.

**Checker's correction:** SendRequestTests' handler cannot be promoted as is, because its Sent holds snapshot tuples (Method, Url, Headers, Body) while the others need the HttpRequestMessage; keep it, and give the shared one Sent of HttpRequestMessage, Bodies, and a (request, body) overload for the five AI handlers. The 107 Presentation lines also include GatedHandler and HangingHandler (18 lines), which should stay, so about 190 is an estimate, not a count.

**What changes:** A failing test points at a shared handler; test files in the Ghostman.Core.Tests and Ghostman.Presentation.Tests namespaces need a using.

**Also touches:** tests/Ghostman.Core.Tests/AiTestGeneratorTests.cs:12, tests/Ghostman.Core.Tests/AuthTypesTests.cs:395, tests/Ghostman.Core.Tests/BrowserFallbackTests.cs:12, tests/Ghostman.Core.Tests/ChosenFilesTests.cs:24, tests/Ghostman.Core.Tests/CollectionRunnerTests.cs:10, tests/Ghostman.Core.Tests/DocumentationTests.cs:13, tests/Ghostman.Core.Tests/ErrorMessageTests.cs:75, tests/Ghostman.Core.Tests/GeminiClientTests.cs:15, tests/Ghostman.Core.Tests/MultiProviderAiTests.cs:13, tests/Ghostman.Core.Tests/NetworkOptionsTests.cs:102, tests/Ghostman.Core.Tests/RequestExecutorTests.cs:10, tests/Ghostman.Core.Tests/RequestParentsTests.cs:14, tests/Ghostman.Core.Tests/ResponseDecodingTests.cs:11, tests/Ghostman.Core.Tests/ScriptApiTests.cs:81, tests/Ghostman.Core.Tests/ScriptedRequestTests.cs:12, tests/Ghostman.Core.Tests/SharingHttpTests.cs:797, tests/Ghostman.Core.Tests/SharingHttpsOnlyTests.cs:38, tests/Ghostman.Core.Tests/UpdateCheckerTests.cs:224, tests/Ghostman.Core.Tests/UpdateCheckerTests.cs:246, tests/Ghostman.Core.Tests/UpdateCheckerTests.cs:255, tests/Ghostman.Presentation.Tests/AiTestRunnerViewModelTests.cs:14, tests/Ghostman.Presentation.Tests/BodyTypesTests.cs:187, tests/Ghostman.Presentation.Tests/BrowserHostsViewModelTests.cs:18, tests/Ghostman.Presentation.Tests/DocumentationViewModelTests.cs:13, tests/Ghostman.Presentation.Tests/GeminiViewModelTests.cs:13, tests/Ghostman.Presentation.Tests/ParentSettingsViewModelTests.cs:12, tests/Ghostman.Presentation.Tests/ScriptsViewModelTests.cs:20, tests/Ghostman.Presentation.Tests/SharingViewModelTests.cs:411, tests/Ghostman.Presentation.Tests/VariableScopeTests.cs:37

### 5. src/Ghostman.Core/Models/AuthDef.cs, lines 141-321

**Done in:** `417086e`

**What:** The hand-written AuthDef JSON converter lists every one of the ~60 properties twice (a read case and a write line) plus each default value a second time.

**Replace with:** Loop over a static table: static readonly PropertyInfo\[\] Props = typeof(AuthDef).GetProperties().Where(p =\> p.GetCustomAttribute\<JsonIgnoreAttribute\>() == null).ToArray(); static readonly AuthDef Defaults = new(). Read: look up the property by name, set via the existing Str/Bool helpers by PropertyType, keep the special Type case, Skip unknown names. Write: Type first, then each property, always for the first seven and otherwise only when !Equals(value, default). About 45-50 lines instead of 181.

**Checker's note:** Proven with a compiled copy: a 40-line loop converter read and wrote 6,810 inputs (every property, wrong types, nulls, random values) byte-for-byte like the original. Add a golden test (about 15 lines) that pins property order, since reordering or inserting properties would now change the wire bytes and content hashes.

**Also touches:** src/Ghostman.Core/Sharing/SyncSecrets.cs:15

### 6. src/Ghostman.Desktop/Views/KeyValueGrid.cs, lines 126-391

**Done in:** `edecbd0`

**What:** BuildHeader and CreateRow spell out the column layout, enable check, key/value/description boxes and delete button separately for each grid kind.

**Replace with:** One column string per kind: `Columns => Kind switch { PathVariables => "1.5*,2*,1.5*", FormData => "28,1.5*,36,2*,32,1.5*,28", Files => "28,1.5*,0,2*,32,1.5*,28", _ => "28,1.5*,2*,1.5*,28" }`, used as `new ColumnDefinitions(Columns)` (as VariablesGrid already does). Header titles come from a string\[\] per kind in one loop. Add small helpers At(grid, column, control), Check(name, property), Box(box, name, property) and QuietButton(name, content, size, click). CreateRow then builds check, key, value, description and delete once, adding the file check and Browse button only for form kinds.

**Checker's note:** The three rows differ only as described; the saving is a sketch, not a build. Keep the fallback where a FormData or Files grid gets an item that is not a FormField (it uses the five-column row), and leave the path-variable row without automation names or say that it gains them.

**Also touches:** src/Ghostman.Desktop/Views/VariablesGrid.cs:113, src/Ghostman.Desktop/Views/VariablesGrid.cs:184

### 7. Ghostman.sln, lines 1-131

**Done in:** `bd3524c`

**What:** The solution file is 131 lines, 84 of them a generated configuration matrix for 7 projects.

**Replace with:** The SDK's XML solution format: `dotnet sln migrate` writes Ghostman.slnx (about 18 lines), then delete Ghostman.sln and change the two "Ghostman.sln" strings in PackageIsolationTests.

**Checker's note:** Ran dotnet sln migrate on a copy: 131 lines become 18. Only PackageIsolationTests:24 and :28 name the old file and must change; delete Ghostman.sln in the same commit, or dotnet build in the root finds two solutions.

**What changes:** Developers need an IDE that opens .slnx (Visual Studio 2022 17.14+ or a current Rider).

**Also touches:** tests/Ghostman.Desktop.Tests/PackageIsolationTests.cs:24, tests/Ghostman.Desktop.Tests/PackageIsolationTests.cs:28

### 8. src/Ghostman.Desktop/Views/DeleteCollectionDialog.cs, lines 1-131

**Done in:** `3ad84cf`

**What:** DeleteCollectionDialog rebuilds TextPromptDialog (input, error line, OK/Cancel row, Ask) to add a message and an exact-name check.

**Replace with:** src/Ghostman.Desktop/Views/TextPromptDialog.cs `Ask`, with optional `message`, `okText` and `Func<string?, string?> validate` parameters; the call at SidebarView.axaml.cs:191 passes the message, "Delete" and the ordinal name check

**Checker's correction:** Ask also needs a danger-button option, a visible label separate from the automation name 'Collection name', and clearing the error on any change, so about 23 lines come back. Control names change to PromptInput, PromptError and OkButton; no qa script uses the old ones, but the test at CollectionsTreeTests.cs:293 does.

**What changes:** Control names in the delete dialog change for tests and the UI driver; the exact-name check must stay ordinal.

**Also touches:** src/Ghostman.Desktop/Views/TextPromptDialog.cs:15-104, src/Ghostman.Desktop/Views/SidebarView.axaml.cs:191, tests/Ghostman.Desktop.Tests/CollectionsTreeTests.cs:293-331

### 9. src/Ghostman.Presentation/ViewModels/IWorkspacePrompts.cs, lines 1-76

**Done in:** `388b523`

**What:** IWorkspacePrompts, NullWorkspacePrompts and MainViewModel.AttachPrompts are a layer with one real implementation that only copies methods to delegates the view models already expose.

**Replace with:** AvaloniaWorkspacePrompts sets the delegates itself (`vm.AskX = ...`), as SidebarView.axaml.cs:186-220 already does; MainViewModel.cs:848-849 calls an AskExportPath delegate

**Checker's note:** No test implements the interface, the constructor argument is never passed, and MainViewModel.AskExportPath already exists for line 849. ADR 0082 line 23 mentions NullWorkspacePrompts; the count overlaps ids 198 and 199.

**What changes:** The compiler no longer checks that every prompt is supplied; a forgotten delegate acts as cancel.

**Also touches:** src/Ghostman.Presentation/ViewModels/MainViewModel.cs:31,142-181,848-849, src/Ghostman.Desktop/Views/AvaloniaWorkspacePrompts.cs:11-179, tests/Ghostman.Presentation.Tests/AsyncFlowsAndSyncCoordinatorTests.cs:170

### 10. src/Ghostman.Presentation/ViewModels/RequestEditorViewModel.cs, lines 572-602

**Done in:** `3b7cee8`

**What:** The view-model file picker for form-data rows is dead: no view uses BrowseFileCommand and the only real AskFormFilePaths always returns null.

**Replace with:** nothing; KeyValueGrid.BrowseFiles is the picker the app uses

**Checker's note:** BrowseFileCommand has no view and the real AskFormFilePaths returns null; KeyValueGrid has its own picker and records the files. The binary-file picker and its test stay.

**Also touches:** src/Ghostman.Presentation/ViewModels/RequestEditorViewModel.cs:30, src/Ghostman.Presentation/ViewModels/MainViewModel.cs:52, src/Ghostman.Presentation/ViewModels/MainViewModel.cs:158, src/Ghostman.Presentation/ViewModels/MainViewModel.cs:373-374, src/Ghostman.Presentation/ViewModels/MainViewModel.cs:382, src/Ghostman.Presentation/ViewModels/RequestTabViewModel.cs:13, src/Ghostman.Presentation/ViewModels/RequestTabViewModel.cs:58, src/Ghostman.Presentation/ViewModels/IWorkspacePrompts.cs:21, src/Ghostman.Presentation/ViewModels/IWorkspacePrompts.cs:56, src/Ghostman.Desktop/Views/AvaloniaWorkspacePrompts.cs:95, tests/Ghostman.Presentation.Tests/BodyTypesTests.cs:257, tests/Ghostman.Presentation.Tests/ChosenFilesViewModelTests.cs:34, tests/Ghostman.Presentation.Tests/RawLanguageAndMultiFileTests.cs:93

### 11. src/Ghostman.Core/Ai/DocumentationGenerator.cs, lines 96-212

**Done in:** `6793878`

**What:** The same generate-one-item loop (cancel check, report progress, skip when present, try, count, collect the error) is written three times here and a fourth time in TestSuiteGenerator, with duplicate progress and result records and a duplicate LastSavedResponse.

**Replace with:** One shared batch class holding missingOnly, progress, total, ct, Generated, Skipped, Errors and completed, with: async Task StepAsync(string kind, string name, string? existing, Func\<Task\> generate) { ct.ThrowIfCancellationRequested(); progress?.Report(new(completed++, total, name)); if (missingOnly && !string.IsNullOrWhiteSpace(existing)) { Skipped++; return; } try { await generate(); Generated++; } catch (Exception ex) when (ex is not OperationCanceledException) { Errors.Add(\$"{kind} \\{name}\\: {ex.Message}"); } }. Callers become a foreach with one StepAsync call. One progress record, one result record and one LastSavedResponse serve both generators.

**Checker's note:** The loops, records and LastSavedResponse are the same apart from label, property and call. Approximate count; two test files need the shared record name.

**Also touches:** src/Ghostman.Core/Ai/TestSuiteGenerator.cs:19, src/Ghostman.Core/Ai/TestSuiteGenerator.cs:82, src/Ghostman.Core/Ai/TestSuiteGenerator.cs:126, src/Ghostman.Presentation/ViewModels/DocumentationViewModel.cs:163, src/Ghostman.Presentation/ViewModels/AiTestRunnerViewModel.cs:287

### 12. tests/Ghostman.Core.Tests/ServerHardeningTests.cs, lines 16-24

**Done in:** `ae7fbe3`

**What:** Starting the real server with the TestAuth scheme, then building a client with a token, is written out about 24 times.

**Replace with:** Move ServerHardeningTests.Start into the already linked tests/Ghostman.Core.Tests/TestAuth.cs as TestServer.Start(store, syncState, emailSender, configureLogging, params settings), with extension methods app.Http(token) and app.Sharing(token) (about 22 lines).

**Checker's correction:** Summing the start-up and client lines at each call site gives about 115 saved, less 22 for the helper, so about 95 rather than 120 (estimate). The proposed Start signature also lacks requiredScope, which SharingHttpTests.cs:155 needs.

**Also touches:** tests/Ghostman.Core.Tests/SharingHttpTests.cs:23, tests/Ghostman.Core.Tests/SharingHttpTests.cs:155, tests/Ghostman.Core.Tests/SharingHttpTests.cs:170, tests/Ghostman.Core.Tests/SharingHttpTests.cs:299, tests/Ghostman.Core.Tests/SharingHttpTests.cs:323, tests/Ghostman.Core.Tests/SharingHttpTests.cs:347, tests/Ghostman.Core.Tests/SharingHttpTests.cs:378, tests/Ghostman.Core.Tests/SharingHttpTests.cs:425, tests/Ghostman.Core.Tests/SharingHttpTests.cs:528, tests/Ghostman.Core.Tests/SharingHttpTests.cs:569, tests/Ghostman.Core.Tests/SharingHttpTests.cs:590, tests/Ghostman.Core.Tests/SharingHttpTests.cs:659, tests/Ghostman.Core.Tests/SharingHttpTests.cs:682, tests/Ghostman.Core.Tests/SharingHttpTests.cs:718, tests/Ghostman.Core.Tests/TeamsTests.cs:314, tests/Ghostman.Core.Tests/TeamsTests.cs:377, tests/Ghostman.Core.Tests/TeamsTests.cs:400, tests/Ghostman.Core.Tests/TeamsTests.cs:431, tests/Ghostman.Core.Tests/LegalPagesTests.cs:15, tests/Ghostman.Core.Tests/CanarySecretTests.cs, tests/Ghostman.Core.Tests/ServerExceptionHandlerTests.cs, tests/Ghostman.Presentation.Tests/SharingViewModelTests.cs:55, tests/Ghostman.Presentation.Tests/SharingViewModelTests.cs:1140

### 13. tests/Ghostman.Presentation.Tests/BulkEditTests.cs, lines 95-206

**Done in:** `d9990cd`

**What:** Six BulkEdit.Parse facts (95-175 and 196-206) are the same call with different text and row-by-row asserts.

**Replace with:** \[Theory\] \[InlineData("key1:val1\nkey2:val2", "key1=val1\|key2=val2")\] \[InlineData("//key1:val1\n// key2:val2\n// key3:val3", "//key1=val1\|//key2=val2\|//key3=val3")\] \[InlineData("foo:bar:baz", "foo=bar:baz")\] \[InlineData("solo\n// soloDisabled", "solo=\|//soloDisabled=")\] \[InlineData("k: v\nk2: twoSpaces", "k=v\|k2= twoSpaces")\] \[InlineData("\n \n\t\nfoo:bar\n\n // \n\n", "foo=bar")\] public void Parse_reads_rows(string text, string expected) =\> Assert.Equal(expected, string.Join("\|", BulkEdit.Parse(text).Select(r =\> \$"{(r.Enabled ? "" : "//")}{r.Key}={r.Value}")));

**Checker's note:** Checked against BulkEdit.Parse: all six expected strings are right and carry every key, value, count and enabled state asserted today. The description, null/empty and round-trip facts stay.

### 14. tests/Ghostman.Presentation.Tests/SharingViewModelTests.cs, lines 35-46

**Done in:** `b61b632`

**What:** The same in-memory IAppDataStore is written again in 14 other Presentation test classes, although a top-level MemStore already exists here.

**Replace with:** MemStore at SharingViewModelTests.cs:35, with one added line for MainViewModelTests: public int SaveCount { get; private set; }, counted in Save.

**Checker's note:** All 14 copies were opened: 12 are the same five lines, one adds LoadWarning (nothing reads it) and one adds SaveCount (read at MainViewModelTests.cs:802-827, so MemStore must count). GraphQLViewModelTests is in namespace Ghostman.Presentation.Tests and needs 'using Ghostman.Tests;'; all src callers of Backup ignore its result.

**Also touches:** tests/Ghostman.Presentation.Tests/BreadcrumbTests.cs:11, tests/Ghostman.Presentation.Tests/BrowserHostsViewModelTests.cs:12, tests/Ghostman.Presentation.Tests/ChosenFilesViewModelTests.cs:11, tests/Ghostman.Presentation.Tests/CollectionFoldersViewModelTests.cs:507, tests/Ghostman.Presentation.Tests/CollectionsViewModelTests.cs:310, tests/Ghostman.Presentation.Tests/GraphQLViewModelTests.cs:21, tests/Ghostman.Presentation.Tests/MainViewModelTests.cs:11, tests/Ghostman.Presentation.Tests/ParentSettingsViewModelTests.cs:22, tests/Ghostman.Presentation.Tests/PersistentCookiesTests.cs:19, tests/Ghostman.Presentation.Tests/PostmanEnvironmentTests.cs:138, tests/Ghostman.Presentation.Tests/RequestSettingsTests.cs:157, tests/Ghostman.Presentation.Tests/ScriptsViewModelTests.cs:14, tests/Ghostman.Presentation.Tests/VariableScopeTests.cs:47, tests/Ghostman.Presentation.Tests/VariablesViewModelTests.cs:11

### 15. src/Ghostman.Core/Http/OAuth2TokenClient.cs, lines 44-73

**Done in:** `2d5b4f0`

**What:** BuildAuthorizationUrl, the authorizationCode/codeVerifier parameters, the authorization_code case and ExpiresIn serve a browser sign-in flow that does not exist.

**Replace with:** nothing. Let the two authorization_code grants return a clear 'not supported yet' error from the switch.

**Checker's note:** No production caller builds the URL or passes a code, and the backlog has no OAuth item. The switch needs its own message, because the default text ('does not use a token endpoint') would be wrong for these grants.

**What changes:** An authorization code grant shows a local message instead of posting an empty code.

**Also touches:** src/Ghostman.Core/Http/OAuth2TokenClient.cs:13, src/Ghostman.Core/Http/OAuth2TokenClient.cs:21, src/Ghostman.Core/Http/OAuth2TokenClient.cs:32, src/Ghostman.Core/Http/OAuth2TokenClient.cs:78, src/Ghostman.Core/Http/OAuth2TokenClient.cs:105, src/Ghostman.Core/Http/OAuth2TokenClient.cs:156, src/Ghostman.Core/Http/OAuth2TokenClient.cs:169, tests/Ghostman.Core.Tests/AuthTypesTests.cs:119

### 16. tests/Ghostman.Desktop.Tests/CollectionsTreeTests.cs, lines 25-38

**Done in:** `b4b219d`

**What:** The helpers Shown(), Click(Button) and Named\<T\>() are copied between the Desktop test classes.

**Replace with:** One copy of each in tests/Ghostman.Desktop.Tests/TestShell.cs, used through 'using static Ghostman.Desktop.Tests.TestShell;'.

**Checker's note:** Bodies compared: Shown is identical in 5 files, Click in 6, and Named/Find in 4 (RequestEditorTests calls it Find, so its calls are renamed). The added using lines are offset by the blank lines removed; the different Shown and Named in TabStripTests, SharingAccountTests and UiDriverTests stay.

**Also touches:** tests/Ghostman.Desktop.Tests/AccessibilityTests.cs:18, tests/Ghostman.Desktop.Tests/EnvironmentsTests.cs:19, tests/Ghostman.Desktop.Tests/RequestEditorTests.cs:27, tests/Ghostman.Desktop.Tests/ResponseViewerTests.cs:28, tests/Ghostman.Desktop.Tests/SharingAccountTests.cs:68, tests/Ghostman.Desktop.Tests/TabStripTests.cs:38, tests/Ghostman.Desktop.Tests/DialogWindowTests.cs:16

### 17. src/Ghostman.Presentation/ViewModels/CollectionOrganizer.cs, lines 76-165

**Done in:** `2710643`

**What:** TryDrop repeats, branch by branch, the checks that CanDrop on its first line has already made.

**Replace with:** if (!CanDrop(source, target)) return false; var from = ownerOf(source!)!; var to = ownerOf(target!)!; var before = target as RequestDef; var folder = before == null ? target as Folder : to.Folders.FirstOrDefault(x =\> x.Id == before.FolderId); if (source is Folder f) from.MoveFolder(f, folder); else if (source is RequestDef r) { if (from == to) { from.MoveRequest(r, folder); if (before != null) to.Requests.Move(to.Requests.IndexOf(r), to.Requests.IndexOf(before)); } else { from.RemoveRequest(r); r.ResetIdentity(); r.FolderId = folder?.Id; to.Requests.Insert(before == null ? to.Requests.Count : to.Requests.IndexOf(before), r); } } if (folder != null) folder.IsExpanded = true; to.IsExpanded = true; onMoved(to, folder); return true;

**Checker's note:** Traced every branch: after CanDrop the repeated checks cannot fail.

**Also touches:** src/Ghostman.Core/Models/Collection.cs:236-253, src/Ghostman.Presentation/ViewModels/CollectionsViewModel.cs:274-280

### 18. src/Ghostman.Desktop/Views/AvaloniaWorkspacePrompts.cs, lines 20-156

**Done in:** `c4c9a7d`

**What:** Five near-identical open-file pickers and two save pickers differ only in title and file types.

**Replace with:** `static async Task<string?> PickFile(Window w, string title, FilePickerFileType? type = null) { if (!w.StorageProvider.CanOpen) return null; var files = await w.StorageProvider.OpenFilePickerAsync(new() { Title = title, FileTypeFilter = type is null ? null : [type, FilePickerFileTypes.All] }); return files.FirstOrDefault()?.TryGetLocalPath(); }` and a matching PickSave

**Checker's correction:** The pickers differ only in title, filter and owner window. Recounted at about 60 lines including the two in SidebarView; PickSave needs optional extension and file types.

**What changes:** A pick that is not a local file returns null where Path.LocalPath was used.

**Also touches:** src/Ghostman.Desktop/Views/SidebarView.axaml.cs:195-220

### 19. tools/make-icon.ps1, lines 1-59

**Done in:** `fab5d36`

**What:** One-off icon generator whose output is already committed and whose default output path is in the removed src\Ghostman.App project.

**Replace with:** nothing

**Checker's note:** Only its own usage comment mentions it, its default output folder no longer exists, and the .ico is tracked.

**What changes:** The icon can be redrawn only from git history.

**Also touches:** src/Ghostman.Desktop/Assets/Ghostman.ico

### 20. src/Ghostman.Presentation/ViewModels/CollectionsViewModel.cs, lines 187-230

**Done in:** `0ccff2d`

**What:** IsCollectionSelected, IsFolderSelected, IsRequestSelected, CanCreateFolder and CanMove, with their change notifications and those of MoveTargets, are left from bound menus that no longer exist.

**Replace with:** nothing; tests assert on Selected or MoveTargets instead

**Checker's note:** No Desktop or .axaml use, and the menu reads MoveTargets when it opens. Three CanMove asserts become MoveTargets asserts.

**Also touches:** src/Ghostman.Presentation/ViewModels/CollectionsViewModel.cs:20-25, src/Ghostman.Presentation/ViewModels/CollectionsViewModel.cs:57-58, src/Ghostman.Presentation/ViewModels/CollectionsViewModel.cs:81, src/Ghostman.Desktop/Views/SidebarView.axaml.cs:289, tests/Ghostman.Presentation.Tests/CollectionsManageTests.cs:165, tests/Ghostman.Presentation.Tests/CollectionsManageTests.cs:320, tests/Ghostman.Presentation.Tests/CollectionFoldersViewModelTests.cs:62, tests/Ghostman.Presentation.Tests/CollectionFoldersViewModelTests.cs:196, tests/Ghostman.Presentation.Tests/CollectionFoldersViewModelTests.cs:452

### 21. src/Ghostman.Core/Ai/AiProviderFactory.cs, lines 15-107

**Done in:** `59b7fdb`

**What:** The provider catalog spells out nine arguments for each of nine providers, although most are false, "" or \[\], and DefaultModel is always the first of DefaultModels.

**Replace with:** Give AiProviderDescriptor defaults (IsCliAgent = false, RequiresApiKey = false, SupportsBaseUrl = false, DefaultBaseUrl = "", ApiKeyEnvVar = "", DefaultModels null read as \[\]) and make DefaultModel a computed property, DefaultModels.FirstOrDefault() ?? "". Each CLI entry becomes one line: new(AiProviderKind.ClaudeCli, "Claude Code (CLI)", IsCliAgent: true).

**Checker's note:** In every HTTP entry the first model equals DefaultModel, and all other dropped arguments are defaults.

**Also touches:** src/Ghostman.Core/Ai/IAiProvider.cs:24

### 22. tests/Ghostman.Core.Tests/AiTestGeneratorTests.cs, lines 24-36

**Done in:** `cea5f45`

**What:** The helper that builds a Gemini reply JSON, InteractionJson(string), is copied in five test classes.

**Replace with:** One static AiReply.Json(string text) in a Core.Tests file linked into Presentation.Tests, best in the same file as the shared StubHandler.

**Checker's note:** All five copies were opened and differ only in the id string, which no test asserts. Files in the Ghostman.Core.Tests and Ghostman.Presentation.Tests namespaces may need a using, and Presentation.Tests needs one Compile link.

**Also touches:** tests/Ghostman.Core.Tests/DocumentationTests.cs:25, tests/Ghostman.Core.Tests/GeminiClientTests.cs:28, tests/Ghostman.Presentation.Tests/AiTestRunnerViewModelTests.cs:23, tests/Ghostman.Presentation.Tests/DocumentationViewModelTests.cs:22, tests/Ghostman.Presentation.Tests/GeminiViewModelTests.cs:17

### 23. src/Ghostman.Presentation/ViewModels/TabsViewModel.cs, lines 73-193

**Done in:** `da414b6`

**What:** Eight Open methods each hand-write the same find, refresh, select or create-and-add sequence.

**Replace with:** One helper: RequestTabViewModel OpenOrAdd(Func\<RequestTabViewModel, bool\> isIt, Func\<RequestTabViewModel\> create, Action\<RequestTabViewModel\>? refresh = null) { if (Items.FirstOrDefault(isIt) is { } open) { refresh?.Invoke(open); return Selected = open; } var tab = create(); Items.Add(tab); return Selected = tab; } Example: OpenRunner(target, create) =\> OpenOrAdd(t =\> t.Runner?.Target == target, () =\> new(send, CloseAsync, kind: TabKind.Runner, runner: create()), t =\> t.Runner!.RefreshRequests()). Environments, Settings and Teams share OpenSpecial(kind), which replaces AddSpecial.

**Checker's note:** About 77 lines become 27; each sub-view-model is set only for its own tab kind, so the kind check is redundant.

**Also touches:** src/Ghostman.Presentation/ViewModels/MainViewModel.cs:746, src/Ghostman.Presentation/ViewModels/MainViewModel.cs:798, src/Ghostman.Presentation/ViewModels/MainViewModel.cs:838, src/Ghostman.Presentation/ViewModels/MainViewModel.cs:861

### 24. src/Ghostman.Presentation/ViewModels/RequestEditorViewModel.cs, lines 652-761

**Done in:** `06a2a71`

**What:** Generating documentation and generating tests each hand-roll a cancellation source, a busy flag and its negation that AsyncRelayCommand already provides.

**Replace with:** CommunityToolkit AsyncRelayCommand(Func\<CancellationToken, Task\>) with Cancel() and IsRunning. GenerateDocumentationCommand = new(GenerateDocumentationInternalAsync); CancelGenerateDocumentationCommand = new(GenerateDocumentationCommand.Cancel); the method takes ct and is: if (GenerateDocumentationAsync == null) return; DocsErrorMessage = ""; try { Documentation = await GenerateDocumentationAsync(DocsInstructions, ct); } catch (OperationCanceledException) { ... } catch (Exception ex) { ... }. The same for tests. The view binds GenerateDocumentationCommand.IsRunning and !GenerateDocumentationCommand.IsRunning.

**Checker's note:** Holds only if both MainViewModel calls (740, 832) check CanExecute(null) first, because the toolkit's ExecuteAsync does not. The six bindings are where the finding says.

**Also touches:** src/Ghostman.Desktop/Views/RequestWorkspaceView.axaml:342, src/Ghostman.Desktop/Views/RequestWorkspaceView.axaml:385, src/Ghostman.Desktop/Views/RequestWorkspaceView.axaml:415, src/Ghostman.Desktop/Views/RequestWorkspaceView.axaml:567, src/Ghostman.Desktop/Views/RequestWorkspaceView.axaml:575, src/Ghostman.Desktop/Views/RequestWorkspaceView.axaml:585, src/Ghostman.Presentation/ViewModels/MainViewModel.cs:739-740, src/Ghostman.Presentation/ViewModels/MainViewModel.cs:831-832

### 25. src/Ghostman.Core/Http/BulkEdit.cs, lines 7-74

**Done in:** `74c0a10`

**What:** ToText and Parse are hand-expanded loops, 75 lines for joining and splitting key:value lines.

**Replace with:** ToText: string.Join("\n", rows.Where(r =\> !string.IsNullOrWhiteSpace(r.Key) \|\| !string.IsNullOrWhiteSpace(r.Value)).Select(r =\> \$"{(r.Enabled ? "" : "//")}{r.Key}:{r.Value}")). Parse: one foreach over (text ?? "").Split(\['\r','\n'\]) that trims, strips a leading //, skips blanks, splits at the first ':', drops one leading space of the value and looks up the description in the existing rows by key. The whole file is about 28 lines.

**Checker's note:** The shorter form handles CR, LF, trim, // and first-colon rules the same. Not compiled.

**What changes:** ToText(null) throws; only a test passes null.

**Also touches:** tests/Ghostman.Presentation.Tests/BulkEditTests.cs:21

### 26. src/Ghostman.Server/ServerApp.cs, lines 389-391

**Done in:** `4961274`

**What:** The unversioned copies of every route, kept for clients installed before /v1.

**Replace with:** Map only "/v1" and "/v1/status" (both foreach loops and the Map wrapper go). The 12-line isSyncRoute test becomes `ctx.Request.Path.StartsWithSegments("/v1", out var rest) && !rest.StartsWithSegments("/status") && !rest.StartsWithSegments("/account")`.

**Checker's note:** ADR 0049 lets the aliases go when the hosted service opens; it is deployed, the client moved to v1/ in 2c9c836 and v1.0.0 to v1.3.0 ship with v1/ paths. ServerIssuerTests has 10 more /collections calls to change to /v1/collections; an outside monitor polling /status cannot be ruled out from the repo.

**What changes:** Unversioned URLs answer 404; during maintenance or below the minimum version an unknown /v1 path answers 503 or 426 instead of 404.

**Also touches:** src/Ghostman.Server/ServerApp.cs:272, src/Ghostman.Server/ServerApp.cs:364, src/Ghostman.Server/ServerApp.cs:394, tests/Ghostman.Core.Tests/SharingHttpTests.cs:215, tests/Ghostman.Core.Tests/ServerIssuerTests.cs:63

### 27. src/Ghostman.Desktop/Views/AiTestRunnerView.axaml, lines 138-208

**Done in:** `8155206`

**What:** The step row, PASS/FAIL row and console row templates are repeated in the two runner views.

**Replace with:** Three keyed DataTemplates in shared resources, used as `ItemTemplate="{StaticResource RunnerStepRow}"` and so on

**Checker's note:** The three templates match apart from the listed differences. ConsoleLine has only Level and Text, so the AI runner's Message binding shows nothing today.

**What changes:** The AI test runner's console lines show their text, its rows can show the next request, and its error text size may change slightly.

**Also touches:** src/Ghostman.Desktop/Views/CollectionRunnerView.axaml:119-176

### 28. src/Ghostman.Core/Sharing/WorkspaceSync.cs, lines 29-98

**Done in:** `fc627cf`

**What:** FindItem, RemoveAny and the two FindCollectionFor... methods each hand-walk the same lists that AllItems() already enumerates.

**Replace with:** Make AllItems a static AllItems(AppData). FindItem becomes AllItems(data).FirstOrDefault(i =\> i.Id == id), as CollectionSync.Find does. RemoveAny becomes a switch on that item (Collection, EnvironmentSet, Folder, RequestDef, GlobalsSyncItem). The two collection lookups become one Home(data, collectionId, folderId, Func\<Collection,bool\> holds) with four FirstOrDefault calls joined by ??.

**Checker's note:** Same five item kinds and the same lookup order; recounted about 46. Keep the RemoveAny switch covering all five kinds.

**What changes:** Removing globals that are already empty and never synced becomes a no-op.

**Also touches:** src/Ghostman.Core/Sharing/WorkspaceSync.cs:294, src/Ghostman.Core/Sharing/CollectionSync.cs:49

### 29. tests/Ghostman.Core.Tests/CanarySecretTests.cs, lines 123-263

**Done in:** `a1cdb80`

**What:** Eight 'for each canary, assert it is absent' loops, and three copies of the same PostgreSQL read loop.

**Replace with:** static void AssertNoCanary(string text) =\> Assert.All(AllCanaries, c =\> Assert.DoesNotContain(c, text)); and for lines 213-256 one loop: foreach (var sql in new\[\] { "select body::text from items where scope_id = @id", "select result::text from push_receipts where scope_id = @id", "select detail::text from audit where scope_id = @id" }) with one command, one reader and AssertNoCanary(reader.IsDBNull(0) ? "" : reader.GetString(0)).

**Checker's note:** Every check stays: wire, file, export, logs, the three tables and the PostgreSQL export still go through AssertNoCanary for all five canaries. The PostgreSQL part compiles only with PG_TESTS, so it must be built with a test database configured.

**What changes:** A null receipt or audit value is treated as empty text instead of throwing.

### 30. src/Ghostman.Desktop/Views/ResponseConverters.cs, lines 9-43

**Done in:** `82bff56`

**What:** StatusBrushConverter is declared as a resource but no binding uses it.

**Replace with:** nothing; the status colour already comes from the ok/redirect/clientError/serverError style classes (RequestWorkspaceView.axaml:28-42, ApplyStatusClass in its code-behind)

**Checker's note:** Only the unused resource and one test refer to it. ADR 0061 decision 2 and ADR 0014 mention the converter, so update that test to read StatusText.Foreground instead of dropping the colour checks.

**Also touches:** src/Ghostman.Desktop/Views/RequestWorkspaceView.axaml:11, tests/Ghostman.Desktop.Tests/ResponseViewerTests.cs:98

### 31. tests/Ghostman.Desktop.Tests/PackageIsolationTests.cs, lines 46-147

**Done in:** `8a6b6e9`

**What:** The Core and Presentation assembly tests (95-147) are the same test twice, and the Assert.All at 46-53 repeats what the exact package list at line 44 already proves.

**Replace with:** Delete 46-53. Merge the two assembly facts: \[Theory\] \[InlineData(typeof(AppData))\] \[InlineData(typeof(MainViewModel))\] public void Assembly_has_zero_references_to_ui_assemblies(Type inAssembly), with one forbidden list and one Assert.DoesNotContain(names, n =\> forbidden.Any(f =\> n.Contains(f, StringComparison.OrdinalIgnoreCase))).

**Checker's note:** The exact package list at line 44 makes 46-53 redundant, and the two assembly facts have identical forbidden lists. The saving is at least 44, and about 50 if the forbidden list is written on one line.

**What changes:** The failure message shows the reference list instead of the custom sentence.

### 32. tests/Ghostman.Core.Tests/CollectionSyncTests.cs, lines 80-663

**Done in:** `dfb9250`

**What:** 'var server = new FakeServer();' opens 24 tests here, and 'var server = new FakeWorkspaceServer();' opens 12 in WorkspaceSyncTests and 8 in SyncSecretsTests.

**Replace with:** A field per test class: readonly FakeServer server = new(); or readonly FakeWorkspaceServer server = new();. xUnit makes a new class instance for every test.

**Checker's note:** Counted 24 + 12 + 8 declarations outside the static helper Conflicting(), each file having one test class, less three fields. No test reassigns server; local deconstructions named server only shadow the field.

**Also touches:** tests/Ghostman.Core.Tests/WorkspaceSyncTests.cs:73, tests/Ghostman.Core.Tests/SyncSecretsTests.cs:57

### 33. src/Ghostman.Core/Scripting/CollectionRunner.cs, lines 88-189

**Done in:** `bfce18b`

**What:** RunAsync repeats a cancelled = true; break; block three times, although the catch below already does that, and spreads the next-index and test counts over nested blocks.

**Replace with:** ct.ThrowIfCancellationRequested() at the top of the while loop and after the step is reported; drop 88-92 and 189. Then: var nextIndex = !hasNext ? index + 1 : nextTarget == null ? -1 : FindRequestIndex(requests, nextTarget); if (nextIndex \< 0 && nextTarget != null) stepError ??= \$"setNextRequest: request '{nextTarget}' was not found in this run."; and var tests = (result.PreRequest?.Tests ?? \[\]).Concat(result.PostResponse?.Tests ?? \[\]).ToList(); passedTests += tests.Count(t =\> t.Passed); failedTests += tests.Count(t =\> !t.Passed);

**Checker's note:** The catch covers every cancel path, and a cancel after the last step is still reported when the check after progress stays.

### 34. src/Ghostman.Desktop/Views/ResponseConverters.cs, lines 44-86

**Done in:** `738c7e0`

**What:** Four one-expression converters are each a full IValueConverter class with a ConvertBack that throws.

**Replace with:** Avalonia.Data.Converters.FuncValueConverter\<TIn,TOut\> static fields in one static class, e.g. `public static readonly FuncValueConverter<bool, string> PassText = new(p => p ? "PASS" : "FAIL");`, `TreeIndent = new(d => new Thickness(d * 16, 0, 0, 0))`, and a `FuncValueConverter<string?, object?>` for the console level that returns UnsetValue by default. Bind them with x:Static and drop the five resource entries. RequestWorkspaceView.axaml.cs:17 (BodyTypeLabel) already does this.

**Checker's note:** FuncValueConverter is already used this way (BodyTypeLabel), its Convert is public for the test, and a string to object? converter can return UnsetValue. The saving excludes StatusBrush, which is id 27.

**What changes:** A value of the wrong type gives UnsetValue instead of FAIL, red or no indent; no bound value is of the wrong type.

**Also touches:** src/Ghostman.Desktop/Views/TreeLineList.cs:89, src/Ghostman.Desktop/Views/RequestWorkspaceView.axaml:12, src/Ghostman.Desktop/Views/RequestWorkspaceView.axaml:756, src/Ghostman.Desktop/Views/RequestWorkspaceView.axaml:941, src/Ghostman.Desktop/Views/RequestWorkspaceView.axaml:970, src/Ghostman.Desktop/Views/GraphQLView.axaml:8, src/Ghostman.Desktop/Views/GraphQLView.axaml:113, tests/Ghostman.Desktop.Tests/ResponseViewerTests.cs:402

### 35. src/Ghostman.Core/Http/QueryParams.cs, lines 68-160

**Done in:** `b40f306`

**What:** SyncFromUrl tracks reused rows with a used\[\] array and an extra equality pass, and ReconcileOnLoad repeats branches that end the same way.

**Replace with:** SyncFromUrl: for each URL pair take `enabled.Find(r => r.Key == key) ?? new KeyValue { Key = key }`, remove it from enabled, set Value, add to next; then add the disabled rows and refill the list. ReconcileOnLoad: return early for no URL pairs and for mirrored rows, then merge and ApplyToUrl when there are enabled rows, else SyncFromUrl.

**Checker's correction:** Keep the in-place path for unchanged keys (a test covers it), and keep 'rows.Count \> 0' on the mirrored check: for '?=x' with no rows Mirrors is true, so returning early would lose the row that is added today. With no URL pairs, enabled rows must still go through ApplyToUrl.

**Also touches:** src/Ghostman.Core/Models/KeyValue.cs:27

### 36. src/Ghostman.Core/Http/AuthSigner.cs, lines 312-411

**Done in:** `5436eae`

**What:** The Hawk and AWS signers build strings with StringBuilder, two copies of a header loop and special cases that change nothing.

**Replace with:** Hawk: one interpolated string for the normalized text and `byte[] combined = [.. prefix, .. bodyBytes, (byte)'\n']` for the payload. AWS: one loop over req.Headers.Concat(req.Content?.Headers ?? Enumerable.Empty\<KeyValuePair\<string, IEnumerable\<string\>\>\>()). Drop EmptySha256 (ReadContentBytes(null) already returns \[\]), the "/" case in CanonicalAwsPath and the "Digest " strip in ParseDigestChallenge, which its regex skips anyway.

**Checker's note:** Each block checked: the skipped header names cannot occur in the other collection, '/' survives split and join, and the regex skips 'Digest '. Not compiled; signature tests must stay green.

**Also touches:** src/Ghostman.Core/Http/AuthSigner.cs:17, src/Ghostman.Core/Http/AuthSigner.cs:233, src/Ghostman.Core/Http/AuthSigner.cs:265, src/Ghostman.Core/Http/AuthSigner.cs:349

### 37. tests/Ghostman.Presentation.Tests/SharingViewModelTests.cs, lines 690-786

**Done in:** `ddea99e`

**What:** The three FirstSignIn_WhenBothLocalAndRemoteExist tests repeat the same 20-line set-up and differ only in the chosen action, the names and the asserts.

**Replace with:** A helper: async Task\<(AppData Data, MemStore Store, string WorkspaceId)\> FirstSync(string user, string cloudName, string localName, FirstSyncAction action) that seeds both sides, sets AskFirstSyncAction, syncs and asserts it was asked. Each test keeps one call and its own asserts.

**Checker's note:** The set-up is the same in all three tests apart from the names and the action, and the backup name, workspace id and collection asserts stay in each test. 37 is a fair estimate.

### 38. tests/Ghostman.Core.Tests/SharingHttpTests.cs, lines 779-795

**Done in:** `56289f3`

**What:** MemoryLoggerProvider is written three times.

**Replace with:** One top-level MemoryLoggerProvider (about 20 lines) in Core.Tests that records level, message and exception and has the Snapshot that ServerExceptionHandlerTests needs.

**Checker's note:** The SharingHttp and Canary copies are identical, and the third is the superset to promote. Remove the leftover in finding 111 first, since it is the only reader of the category.

**Also touches:** tests/Ghostman.Core.Tests/CanarySecretTests.cs:289, tests/Ghostman.Core.Tests/ServerExceptionHandlerTests.cs:109

### 39. src/Ghostman.Presentation/ViewModels/ConflictResolutionViewModel.cs, lines 126-183

**Done in:** `f56f674`

**What:** RestoreVersion has two near-identical branches (remote lost, local lost), each restoring a collection, an environment or a request; pick the losing version once and restore once.

**Replace with:** var (col, env, req) = version.LocalWon ? (version.Remote?.Collection, version.Remote?.Environment, version.Remote?.Request) : ((version.Local as Collection)?.Snapshot(), (version.Local as EnvironmentSet)?.Snapshot(), version.Local as RequestDef); then one if (col != null) {...} else if (env != null) {...} else if (req != null && data.Collections.FirstOrDefault() is { } target) { var r = req.Duplicate(); r.Name = \$"{req.Name} (Restored)"; target.Requests.Add(r); }

**Checker's note:** Duplicate() already resets identities and the types and names match; both branches collapse to one with the same precedence.

**Also touches:** src/Ghostman.Core/Models/RequestDef.cs:275, src/Ghostman.Core/Models/Collection.cs:147, src/Ghostman.Core/Models/EnvironmentSet.cs:60

### 40. src/Ghostman.Presentation/ViewModels/EnvironmentsViewModel.cs, lines 14-187

**Done in:** `460ba83`

**What:** Remove three leftovers: the ConfirmDeleteEnvironment alias, the RemoveCommand alias, and the NewName/AddCommand/Add trio.

**Replace with:** nothing; the UI uses ConfirmDelete, DeleteCommand and NewEnvironmentCommand

**Checker's note:** Recounted 7+2+14; only EnvironmentsViewModelTests uses RemoveCommand and AddCommand. The first test is deleted and the second calls DeleteCommand.

**Also touches:** tests/Ghostman.Presentation.Tests/EnvironmentsViewModelTests.cs:19, tests/Ghostman.Presentation.Tests/EnvironmentsViewModelTests.cs:33

### 41. src/Ghostman.Core/Security/TokenScanner.cs, lines 102-457

**Done in:** `c83f461`

**What:** The 'which kind of token is this' lookup is written four times, and ScanText repeats the same match loop for prefixes, JWT and PEM.

**Replace with:** static string Describe(string v, string fallback) =\> JwtRegex.IsMatch(v) ? "JSON Web Token (JWT)" : PrefixPatterns.FirstOrDefault(p =\> p.Pattern.IsMatch(v)).Description ?? fallback; used by CheckLiteral and the Authorization header. The Bearer and ApiKey branches become CheckLiteral calls. ScanText loops once over \[..PrefixPatterns, (JwtRegex, "JSON Web Token (JWT)"), (PemRegex, "PEM private key block")\].

**Checker's note:** Recounted about 33. The combined table must be declared after JwtRegex and PemRegex, because static fields initialise in text order.

**Also touches:** src/Ghostman.Core/Security/TokenScanner.cs:143, src/Ghostman.Core/Security/TokenScanner.cs:209, src/Ghostman.Core/Security/TokenScanner.cs:429

### 42. src/Ghostman.Core/Models/AuthDef.cs, lines 16-49

**Done in:** `603febb`

**What:** Every AuthDef property has a separately declared backing field only so its setter can call Set(ref ...).

**Replace with:** The C# 14 field keyword: public string Token { get; set =\> Set(ref field, value); } = ""; with the default as the property initialiser. The backing-field block goes.

**Checker's note:** Compiled with the pinned SDK's default C# 14: all 63 properties convert, defaults hold and an equal value raises no event. No LangVersion pin exists and nothing reads the private fields by name.

### 43. src/Ghostman.Core/Ai/TestSuiteGenerator.cs, lines 39-70

**Done in:** `2e63b84`

**What:** Delete GenerateForFolderAsync and GenerateForCollectionAsync, which the app never calls.

**Replace with:** nothing; the two tests call GenerateForRequestsAsync(CollectionRunner.CollectRequests(col, folder), ...)

**Checker's note:** Only two tests call these two methods; the app uses GenerateForRequestsAsync.

**Also touches:** tests/Ghostman.Core.Tests/AiTestGeneratorTests.cs:115, tests/Ghostman.Core.Tests/AiTestGeneratorTests.cs:169

### 44. src/Ghostman.Presentation/ViewModels/RequestEditorViewModel.cs, lines 265-350

**Done in:** `16f3d43`

**What:** Bulk edit is written twice, once for params and once for headers, with hand-written properties.

**Replace with:** \[ObservableProperty\] string paramsBulkText = ""; partial void OnParamsBulkTextChanged(string value) { if (IsParamsBulkEdit) ApplyBulk(Params, value); } and the same for headers, plus one helper replacing SyncCollection: void ApplyBulk(ObservableCollection\<KeyValue\> rows, string? text) { var parsed = BulkEdit.Parse(text ?? "", rows); rows.Clear(); foreach (var r in parsed) rows.Add(r); RaiseContent(); }. The toggle's else branch becomes `else ApplyBulk(Params, ParamsBulkText);`.

**Checker's note:** BulkEditTests read only the public names, which stay. Keep the re-entrancy guard and the order of the row sync.

**What changes:** Rows are updated just before the text change is announced.

**Also touches:** src/Ghostman.Presentation/ViewModels/RequestEditorViewModel.cs:284-294, src/Ghostman.Presentation/ViewModels/RequestEditorViewModel.cs:314-350

### 45. src/Ghostman.Presentation/ViewModels/VariablesViewModel.cs, lines 90-105

**Done in:** `f2f3722`

**What:** ScriptNames, meant for completion in the script editors, is called by no editor.

**Replace with:** nothing

**Checker's note:** Only one test in ScriptsViewModelTests calls ScriptNames.

**Also touches:** tests/Ghostman.Presentation.Tests/ScriptsViewModelTests.cs:199

### 46. src/Ghostman.Desktop/Views/CodeEditor.cs, lines 421-474

**Done in:** `7ff17de`

**What:** CodeEditor repeats VariableTextBox's variable tooltip card (TipFor) and its variable-at-index search (VariableAt).

**Replace with:** Make the card an `internal static object? TipFor(Control box, string name)` in VariableTextBox and call it from both controls. Add `NameAt(string? text, int index)` to Core's VariableScanner and have both VariableAt methods return it.

**Checker's note:** The two cards and the two searches are the same apart from the null check and the brush call. The shared card needs the static brush lookup of id 34, or a brush argument.

**Also touches:** src/Ghostman.Desktop/Views/VariableTextBox.cs:249, src/Ghostman.Desktop/Views/VariableTextBox.cs:294, src/Ghostman.Core/Variables/VariableScanner.cs:22

### 47. src/Ghostman.Core/Ai/CliAgentProvider.cs, lines 101-147

**Done in:** `98a3db4`

**What:** BuildArguments adds arguments one call at a time and repeats the model flag block for each CLI.

**Replace with:** List\<string\> args = kind switch { ClaudeCli =\> \["-p", "--output-format", "text", "--safe-mode"\], GeminiCli =\> \["-p", ""\], CodexCli =\> \["exec", "-"\], \_ =\> \[\] }; if (kind != AiProviderKind.CustomCli && !string.IsNullOrWhiteSpace(model)) args.AddRange(\[kind == AiProviderKind.ClaudeCli ? "--model" : "-m", model.Trim()\]); then the extraArgs line. Keep the comment that explains --safe-mode.

**Checker's note:** Same arguments in the same order for all four CLI kinds, which are the only kinds passed.

### 48. src/Ghostman.Server/PgSharedStore.cs, lines 770-848

**Done in:** `f09538c`

**What:** DeleteAccount deletes the leaver's rows scope by scope and team by team, then deletes them all again in one statement, and picks the next owner in C# from a full member list.

**Replace with:** Select only the scopes and teams the user owns, drop both else branches and the per-row deletes, and let SQL pick: `select email from members where scope_id = @sid and user_id <> @uid and role = 'editor' order by added_at limit 1`; teams: `select user_id, email from team_members where team_id = @tid and user_id <> @uid order by (lower(role) = 'admin') desc, joined_at limit 1`.

**Checker's note:** Migrations confirm it: the final members delete covers every seat, deleting the user cascades team_members, and there is no single-owner constraint. Keep the bound-editor rule (user_id not null, role editor) and run the PostgreSQL tests, since this is account deletion and was checked by reading only.

**Also touches:** src/Ghostman.Server/Migrations/007_teams.sql:12

### 49. src/Ghostman.Desktop/Views/RequestWorkspaceView.axaml, lines 981-1029

**Done in:** `8269e89`

**What:** The 11-line Gemini logo drawing is pasted four times.

**Replace with:** One `<DrawingImage x:Key="GeminiLogo">` in the shared resources and `<Image Source="{StaticResource GeminiLogo}" Width=".." Height=".."/>` in four places

**Checker's note:** DrawingImage with a GeometryDrawing replaces the four copies. Not rendered.

**What changes:** The star fills its box, so it looks about 10% larger and shifts slightly.

**Also touches:** src/Ghostman.Desktop/Views/SettingsView.axaml:366-376, src/Ghostman.Desktop/Views/SettingsView.axaml:383-393

### 50. src/Ghostman.Presentation/ViewModels/TabsViewModel.cs, lines 104-187

**Done in:** `50dd1f6`

**What:** CloseParentSettings, CloseDocumentation, CloseAiTestRunner and CloseMockServer are never called.

**Replace with:** nothing

**Checker's note:** No callers of the four methods.

**Also touches:** src/Ghostman.Presentation/ViewModels/TabsViewModel.cs:139-145, src/Ghostman.Presentation/ViewModels/TabsViewModel.cs:160-166, src/Ghostman.Presentation/ViewModels/TabsViewModel.cs:181-187

### 51. src/Ghostman.Core/Mock/MockServer.cs, lines 54-86

**Done in:** `45f4fba`

**What:** Delete the server's own request log (log, gate, GetLog, ClearLog and the capped add); the view model keeps the log the user sees, so this second copy is only read by a test.

**Replace with:** HitRecorded?.Invoke(hit) in place of RecordHit. MaxLogEntries stays, because MockServerViewModel uses it to cap the visible log.

**Checker's note:** Only MockServerTests reads GetLog; the view model keeps its own list capped at 1,000. The test must count hits through HitRecorded.

**Also touches:** src/Ghostman.Core/Mock/MockServer.cs:26, src/Ghostman.Core/Mock/MockServer.cs:249, src/Ghostman.Presentation/ViewModels/MockServerViewModel.cs:134, tests/Ghostman.Core.Tests/MockServerTests.cs:164

### 52. src/Ghostman.Desktop/Views/BracketHighlightRenderer.cs, lines 57-103

**Done in:** `0cfb393`

**What:** FindMatching writes the forward and backward bracket scans as two mirrored branches.

**Replace with:** `const string Pairs = "(){}[]"; var ch = doc.GetCharAt(offset); var at = Pairs.IndexOf(ch); var mate = Pairs[at ^ 1]; var dir = at % 2 == 0 ? 1 : -1; var depth = 1; for (int i = offset + dir, count = 0; count < 50000 && i >= 0 && i < doc.TextLength; i += dir, count++) { var c = doc.GetCharAt(i); if (c == ch) depth++; else if (c == mate && --depth == 0) { openBracket = new TextSegment { StartOffset = Math.Min(i, offset), Length = 1 }; closeBracket = new TextSegment { StartOffset = Math.Max(i, offset), Length = 1 }; return; } }`

**Checker's note:** Traced both directions: same match, same scan limit and same Open/Close order. Not compiled.

### 53. src/Ghostman.Core/Ai/DocumentationComposer.cs, lines 40-104

**Done in:** `9bd1b54`

**What:** The block that writes the documentation or a placeholder is ten lines, written three times.

**Replace with:** sb.AppendLine(string.IsNullOrWhiteSpace(x.Documentation) ? "\*No folder overview yet.\*" : x.Documentation.Trim()).AppendLine(); at each of the three places. The headingLevel parameters of ComposeRequest and ComposeFolder can become the constant 1.

**Checker's note:** The three blocks differ only in object and placeholder, and no caller passes headingLevel.

### 54. src/Ghostman.Core/Mock/MockServer.cs, lines 8-219

**Done in:** `e782176`

**What:** Remove unused members and a duplicated hit record: loopTask, BaseUrl, MockHit.MatchedRequestName and IsMatched, four interface members nobody reads through IMockServer, and the second RecordHit block.

**Replace with:** One call after the if/else: RecordHit(new(DateTime.Now, method, rawPath, res.StatusCode, match?.Response.Name)); keep Port and IsRunning on the class only, and drop the catch (OperationCanceledException) that comes before an equal catch (Exception).

**Checker's correction:** Keep MockHit.MatchedRequestName or amend ADR 0081, which lists the matched route among the logged fields; the other members are unread. The merged RecordHit call becomes HitRecorded?.Invoke if id 8 is done too.

**Also touches:** src/Ghostman.Core/Mock/MockServer.cs:20, src/Ghostman.Core/Mock/MockServer.cs:72, src/Ghostman.Core/Mock/MockServer.cs:125, src/Ghostman.Core/Mock/MockServer.cs:190, src/Ghostman.Core/Mock/MockServer.cs:208

### 55. src/Ghostman.Core/Postman/PostmanExporter.cs, lines 114-328

**Done in:** `cb80411`

**What:** Headers and query parameters are written with their own copy of WriteField, and every auth case writes its type name twice.

**Replace with:** foreach (var h in headers) WriteField(w, h, "text"); and foreach (var p in r.Params) WriteField(w, p, null); with WriteField taking string? type and skipping "type" when null. WriteAuthPairs starts with w.WriteString("type", property), so each case is just the WriteAuthPairs call.

**Checker's note:** Loop and field shapes match; recounted 25.

**Also touches:** src/Ghostman.Core/Postman/PostmanExporter.cs:180, src/Ghostman.Core/Postman/PostmanExporter.cs:201, src/Ghostman.Core/Postman/PostmanExporter.cs:293

### 56. src/Ghostman.Desktop/Automation/UiDriverServer.cs, lines 178-230

**Done in:** `527e34e`

**What:** Six POST routes repeat the same parse body, answer 400, run on the UI thread, write result steps.

**Replace with:** A local `async Task Act<T>(Func<T, bool> act, string notFound) where T : class { if (ParseBody<T>(req.Body) is not { } body) { await WriteJsonAsync(stream, 400, new { error = "Invalid JSON" }); return; } var ok = await Dispatcher.UIThread.InvokeAsync(() => act(body)); await WriteActionResultAsync(stream, ok, notFound); }`. Each route then becomes `await Act<TargetRequest>(b => driver.Focus(b.Id, b.Name, b.Type, b.Window), "..."); return;`. Also drop the acceptLoop field (line 33), which is assigned and never read.

**Checker's note:** The request types are record classes, so the class constraint fits; keep ConfigureAwait(false) in the helper to match the file. acceptLoop is only assigned.

**Also touches:** src/Ghostman.Desktop/Automation/UiDriverServer.cs:33, src/Ghostman.Desktop/Automation/UiDriverServer.cs:45

### 57. src/Ghostman.Presentation/ViewModels/CollectionRunnerViewModel.cs, lines 131-163

**Done in:** `e202e4a`

**What:** Commands that only wrap a method are wired by hand (a property plus a constructor line) where the toolkit's \[RelayCommand\] generates both.

**Replace with:** \[RelayCommand(CanExecute = nameof(CanRun))\] async Task RunAsync() and so on. Names that stay identical: CollectionRunner Run, Stop, BrowseDataFile, ClearDataFile, ClearResults (5); Gemini ExplainResponse, GenerateTests, InsertTests, BuildRequest, TestConnection, Clear (6); MockServer Start, Stop, Reload, ClearLog, CreateMockUrlVariable (5); AiTestRunner GenerateTests, RunTests, GenerateAndRun, ClearResults (4); Documentation Generate, Refresh (2); Environments NewEnvironment, Import (2).

**Checker's note:** All 24 methods exist without overloads in partial classes, and no code or test needs the concrete command types. CanRun, IsRunning and IsNotBusy/IsNotRunning serve as CanExecute; keep the existing change notifications.

**What changes:** Command property types become IRelayCommand/IAsyncRelayCommand; names, CanExecute and concurrency stay the same.

**Also touches:** src/Ghostman.Presentation/ViewModels/GeminiViewModel.cs:73, src/Ghostman.Presentation/ViewModels/MockServerViewModel.cs:37, src/Ghostman.Presentation/ViewModels/AiTestRunnerViewModel.cs:126, src/Ghostman.Presentation/ViewModels/DocumentationViewModel.cs:62, src/Ghostman.Presentation/ViewModels/EnvironmentsViewModel.cs:47

### 58. src/Ghostman.Presentation/ViewModels/SharingViewModel.cs, lines 218-374

**Done in:** `be03c9f`

**What:** The backoff code is long for what it does: a switch for a doubling series, two offline-message methods, a redundant conditional, and an interval parameter nobody passes.

**Replace with:** public int NextBackoff() =\> CurrentBackoffSeconds = Math.Min(60, 5 \<\< Math.Min(consecutiveFailures++, 4)); string Offline(TimeSpan? retryAfter) { CurrentBackoffSeconds = retryAfter is { TotalSeconds: \> 0 } ra ? (int)Math.Ceiling(ra.TotalSeconds) : NextBackoff(); return \$"Offline (retrying in {CurrentBackoffSeconds}s)"; } and in the loop var delay = TimeSpan.FromSeconds(Math.Max(5, CurrentBackoffSeconds));

**Checker's note:** The doubling series and the Math.Max(5, ...) form give the same delays.

**Also touches:** src/Ghostman.Desktop/Views/MainWindow.Sharing.cs:40

### 59. src/Ghostman.Core/Sharing/ISharingClient.cs, lines 45-69

**Done in:** `6c367dd`

**What:** SharedCollectionInfo has a custom Equals, GetHashCode and SeqEqual that no production code uses.

**Replace with:** A plain record ending in a semicolon; the one test that compares lists uses Assert.Equivalent (or compares JSON).

**Checker's correction:** No production code compares the type, but PgSharedStoreTests:270 needs Assert.Equivalent(..., strict: true), or it silently weakens to a one-way check. Not run: that test only builds when PostgreSQL is configured.

**Also touches:** tests/Ghostman.Core.Tests/PgSharedStoreTests.cs:270

### 60. src/Ghostman.Core/Models/Collection.cs, lines 131-144

**Done in:** `54b4a0a`

**What:** Collection.ContentHash and EnvironmentSet.ContentHash repeat the hashing already written for CollectionDef and EnvironmentDef.

**Replace with:** public string ContentHash() =\> Snapshot().ContentHash(); in both classes, using WorkspaceSync.ContentHash(CollectionDef) and ContentHash(EnvironmentDef).

**Checker's note:** Payload shapes, property order, secret filtering and auth blanking match by reading; not proven by a run. Pin one hash per shape in a test before the change, because a different hash would mark every synced item as edited.

**Also touches:** src/Ghostman.Core/Models/EnvironmentSet.cs:47, src/Ghostman.Core/Sharing/WorkspaceSync.cs:170, src/Ghostman.Core/Sharing/WorkspaceSync.cs:183

### 61. tests/Ghostman.Presentation.Tests/CollectionsDeleteConfirmationTests.cs, lines 45-70

**Done in:** `e7ea465`

**What:** The mismatched-name and different-casing facts are the same test as the Theory right below them.

**Replace with:** Add \[InlineData("Different Name")\] and \[InlineData("production services")\] to the Theory at line 72.

**Checker's note:** Same collection, calls and assert; the two typed names become InlineData rows, so both cases are still tested. 26 lines go and 2 are added.

### 62. src/Ghostman.Presentation/ViewModels/CollectionsViewModel.cs, lines 393-399

**Done in:** `0248d5d`

**What:** NewName, AddCommand and Add() belong to an inline add box that no view has any more.

**Replace with:** nothing; NewCollectionCommand is what the sidebar uses

**Checker's note:** Only one test uses AddCommand; the public Add(Collection) overload stays.

**Also touches:** src/Ghostman.Presentation/ViewModels/CollectionsViewModel.cs:28-30, src/Ghostman.Presentation/ViewModels/CollectionsViewModel.cs:61, src/Ghostman.Presentation/ViewModels/CollectionsViewModel.cs:105, tests/Ghostman.Presentation.Tests/CollectionsViewModelTests.cs:88-99

### 63. src/Ghostman.Desktop/Views/MainWindow.Layout.cs, lines 90-143

**Done in:** `67ae904`

**What:** The width measurement finds ten controls by string name and carries null checks and fallback numbers for controls that always exist.

**Replace with:** The internal fields Avalonia generates for named controls: `Sidebar.CollectionsTab.DesiredSize.Width + Sidebar.HistoryTab.DesiredSize.Width + Sidebar.SidebarNewButton.DesiredSize.Width + 8`

**Checker's note:** The generated fields are internal by default in 11.3.23 and nothing overrides that; all the names are outside data templates. The saving is an estimate.

**What changes:** A renamed control becomes a compile error instead of a silent fallback.

**Also touches:** src/Ghostman.Desktop/Views/SidebarView.axaml:40-315, src/Ghostman.Desktop/Views/RequestWorkspaceView.axaml:48-110

### 64. tests/Ghostman.Presentation.Tests/TeamsViewModelTests.cs, lines 10-20

**Done in:** `71b080e`

**What:** ISignIn is faked four times, two per test project.

**Replace with:** In Presentation, the top-level FakeSignIn at SharingViewModelTests.cs:14, created with Account "alice@x.com" and Subject = "oid-alice". In Desktop, make the FakeSignIn at SharingAccountTests.cs:46 internal and use it in TeamsDialogTests.

**Checker's correction:** The merge works, but the Subject claim is wrong: only AccountViewModel reads Subject, and no Teams test depends on it, so new FakeSignIn("alice@x.com") is enough in both projects and the Desktop fake needs no settable Subject. The Desktop fake is nested and private, so it must become internal and be qualified or moved to its own scope.

**Also touches:** tests/Ghostman.Presentation.Tests/SharingViewModelTests.cs:14, tests/Ghostman.Desktop.Tests/SharingAccountTests.cs:46, tests/Ghostman.Desktop.Tests/TeamsDialogTests.cs:15

### 65. src/Ghostman.Presentation/ViewModels/MainViewModel.cs, lines 136-141

**Done in:** `0f2eda0`

**What:** About 23 commands are declared as a property and then assigned in the constructor, although a named method already exists for each.

**Replace with:** \[RelayCommand\] on the method, as CodeViewModel.Copy already does. MainViewModel: SaveAsync, SaveResponseAsync, RenameResponseAsync, DeleteResponse, ExportResponseAsync, StopAllMocks. RequestEditorViewModel: BrowseBinaryFileAsync, Beautify, ToggleParamsBulkEdit, ToggleHeadersBulkEdit. ResponseViewModel: Copy. GraphQLViewModel: LoadSchemaAsync, UseFileAsync, FillVariables. GrpcViewModel: ChooseDescriptorSetAsync, ExampleMessageAsync. CollectionsViewModel: DeleteAsync, ImportAsync, RenameAsync, Duplicate, NewFolderAsync, NewCollectionAsync.

**Checker's note:** Recounted 22 commands (21 save one line, StopAllMocks two); all methods are free of overloads in their classes, which are partial. Finding 118 may rewrite the two ToggleBulkEdit commands.

**What changes:** Command property types become IRelayCommand/IAsyncRelayCommand; names, CanExecute and concurrency stay the same.

**Also touches:** src/Ghostman.Presentation/ViewModels/MainViewModel.cs:348-353, src/Ghostman.Presentation/ViewModels/MainViewModel.cs:774-775, src/Ghostman.Presentation/ViewModels/RequestEditorViewModel.cs:31-35, src/Ghostman.Presentation/ViewModels/ResponseViewModel.cs:189, src/Ghostman.Presentation/ViewModels/GraphQLViewModel.cs:46-50, src/Ghostman.Presentation/ViewModels/GrpcViewModel.cs:105-120, src/Ghostman.Presentation/ViewModels/CollectionsViewModel.cs:62-70

### 66. src/Ghostman.Core/Ai/IAiProvider.cs, lines 16-19

**Done in:** `ee3af9f`

**What:** Kind, DisplayName, RequiresApiKey and DefaultModels on IAiProvider are never read through the interface.

**Replace with:** Reduce IAiProvider to CompleteAsync. The UI and factory already use AiProviderDescriptor. Drop the four properties from GeminiProvider and AnthropicProvider, RequiresApiKey and DefaultModels from CliAgentProvider, and Kind and DefaultModels with their constructor parameters from OpenAiCompatibleProvider.

**Checker's correction:** Nothing reads these members through the interface, but ADR 0093 defines them in its Decision, so it must be amended in the same change. MultiProviderAiTests line 88 passes the constructor arguments that go.

**Also touches:** src/Ghostman.Core/Ai/GeminiProvider.cs:31, src/Ghostman.Core/Ai/AnthropicProvider.cs:42, src/Ghostman.Core/Ai/CliAgentProvider.cs:43, src/Ghostman.Core/Ai/OpenAiCompatibleProvider.cs:63

### 67. src/Ghostman.Presentation/ViewModels/RequestEditorViewModel.cs, lines 354-395

**Done in:** `b9ee73a`

**What:** The Collection setter with its backing field exists only for tests; the app always resolves the collection through GetCollection.

**Replace with:** public Func\<Collection?\>? GetCollection { get; set; } and public Collection? Collection =\> GetCollection?.Invoke();

**Checker's correction:** An auto-property no longer refreshes the summary, so the test initialisers must set GetCollection before Origin. With the order kept, the Auth.ParentAuthSummary assert at the collection-root test would see the old text.

**Also touches:** src/Ghostman.Presentation/ViewModels/RequestTabViewModel.cs:63, tests/Ghostman.Presentation.Tests/ParentAuthSummaryTests.cs:25

### 68. src/Ghostman.Core/Http/RequestBuilder.cs, lines 96-121

**Done in:** `0c83cc0`

**What:** QueryPart percent-encodes by hand, character by character.

**Replace with:** public static string QueryPart(string text) =\> NotInQuery().Replace(text, m =\> Uri.EscapeDataString(m.Value)); with \[GeneratedRegex(@"%(?\![0-9A-Fa-f\]{2})\|\[^A-Za-z0-9\\.\_~!\$'()\*+,;:@/?%\]+")\] private static partial Regex NotInQuery(); (the class is already partial and has a generated regex).

**Checker's note:** Run on 200,000 random strings: identical for all valid text.

**What changes:** Only text with a lone surrogate, which is not valid Unicode, can encode differently.

### 69. src/Ghostman.Server/SharedStore.cs, lines 489-592

**Done in:** `cc465de`

**What:** Snapshot fills the user map in a separate pass over all people, looks it up again in the scope loop, and repeats the add for team members.

**Replace with:** One local function used in both loops: Guid? IdOf(string? iss, string? sub, string email, DateTime at) { if (iss == null \|\| sub == null) return null; if (!userMap.TryGetValue((iss, sub), out var id)) { userMap\[(iss, sub)\] = id = Guid.NewGuid(); backup.Users.Add(new() { Id = id, Issuer = iss, Subject = sub, Email = email, CreatedAt = at }); } return id; }

**Checker's note:** Same key and record in all three places; recounted 22, not 25.

**Also touches:** src/Ghostman.Server/SharedStore.cs:530, src/Ghostman.Server/SharedStore.cs:584

### 70. src/Ghostman.Desktop/Views/SettingsView.axaml, lines 38-59

**Done in:** `57e366c`

**What:** The listFrame, pill, pillText and demarcated list styles are declared in two views.

**Replace with:** One copy in src/Ghostman.Desktop/Themes/Styles.axaml

**Checker's note:** The setters are identical and no other view uses these classes. Put the ListBox.demarcated style after the ListBoxItem style at Styles.axaml:311, or that style's padding wins.

**Also touches:** src/Ghostman.Desktop/Views/TeamsView.axaml:19-56

### 71. src/Ghostman.Desktop/Views/MainWindow.axaml, lines 5-26

**Done in:** `c6d8266`

**What:** Small dead pieces: an empty Window.Resources, an unused placeholder style, four unused xmlns, and unreferenced members in SettingsView and EnvironmentsView.

**Replace with:** nothing

**Checker's note:** No use of the resources block, the placeholder style, the four prefixes, FocusDefault or ScrollSelectedIntoView, and EnvironmentsView is created only from XAML.

**Also touches:** src/Ghostman.Desktop/Views/SettingsView.axaml.cs:39, src/Ghostman.Desktop/Views/EnvironmentsView.cs:81-83, src/Ghostman.Desktop/Views/EnvironmentsView.cs:172-178

### 72. src/Ghostman.Desktop/Automation/UiAutomationDriver.cs, lines 521-550

**Done in:** `ab749cc`

**What:** MapSpecialKey lists key names that its own Enum.TryParse fallback already resolves.

**Replace with:** Keep only the names that are not Key members: `"ESC" => Key.Escape, "BACKSPACE" or "BS" => Key.Back, "DEL" => Key.Delete, "PGUP" => Key.PageUp, "PGDN" => Key.PageDown, _ => Enum.TryParse<Key>(token, true, out var k) ? k : Key.None`.

**Checker's note:** Every dropped name is a member of Avalonia 11.3.23's Key enum (checked in the DLL) and the fallback ignores case.

### 73. src/Ghostman.Core/Security/TokenScanner.cs, lines 252-399

**Done in:** `05e02c7`

**What:** Five of the seven Scan overloads (Collection, AppData, ItemChange, IEnumerable\<ItemChange\>, IEnumerable\<RequestDef\>) have no production caller.

**Replace with:** nothing; keep ScanDirty(AppData) and Scan(RequestDef). Lines to delete: 252-280 and 319-400. Point the Collection test and CanarySecretTests.cs:113 at ScanDirty, and drop the ItemChange test.

**Checker's correction:** ADR 0057 decision 1 still names Collection, ItemChange and AppData as scanned types, so without an ADR change only the two unused IEnumerable overloads (lines 381-399) can go. The full 111 source and about 17 test lines are possible once that sentence is amended; no production code calls the other three.

**Also touches:** tests/Ghostman.Core.Tests/TokenScannerTests.cs:197, tests/Ghostman.Core.Tests/TokenScannerTests.cs:216, tests/Ghostman.Core.Tests/CanarySecretTests.cs:113

### 74. src/Ghostman.Presentation/ViewModels/CollectionsViewModel.cs, lines 207-213

**Done in:** `e8a1759`

**What:** The alias property AskConfirmDeleteCollection, and the test that exists only to cover it.

**Replace with:** ConfirmDeleteCollection at CollectionsViewModel.cs:205, which the alias forwards to.

**Checker's correction:** No code or XAML uses the alias except its own test, and Delete_collection_with_matching_name_confirms_and_deletes_collection still guards the behaviour. The finding missed that ADR 0038 (decision 2) names the AskConfirmDeleteCollection alias, so that line must be amended with the change.

**Also touches:** tests/Ghostman.Presentation.Tests/CollectionsDeleteConfirmationTests.cs:106

### 75. src/Ghostman.Core/Ghostman.Core.csproj, lines 1-32

**Done in:** `2b585cb`

**What:** TargetFramework, Nullable and ImplicitUsings are repeated in all 7 project files.

**Replace with:** Three properties once in the existing Directory.Build.props; delete them from the 7 csproj files. Also delete RootNamespace and AssemblyName in Ghostman.Desktop.csproj (8-9), which equal the defaults.

**Checker's note:** All seven projects have the same three values, Directory.Build.props already applies to them, and PackageIsolationTests reads only package and project references.

**Also touches:** Directory.Build.props:1, src/Ghostman.Desktop/Ghostman.Desktop.csproj:8, src/Ghostman.Server/Ghostman.Server.csproj:1, src/Ghostman.Presentation/Ghostman.Presentation.csproj:1

### 76. src/Ghostman.Desktop/Views/VariableTextBox.cs, lines 268-269

**Done in:** `3f8a278`

**What:** VariableTextBox.MissingAt is called only by tests.

**Replace with:** nothing; hovering uses TipFor, which returns the same MissingMessage for an unknown variable

**Checker's note:** No src caller; the seven uses are in two test classes. Move one assertion to TipFor for an unknown name so the missing-variable message stays covered.

**Also touches:** tests/Ghostman.Desktop.Tests/VariableTextBoxTests.cs:37, tests/Ghostman.Desktop.Tests/VariableCompletionIntegrationTests.cs:142

### 77. src/Ghostman.Core/Http/JsonTreeNode.cs, lines 17-71

**Done in:** `77074b6`

**What:** Three notifying properties are written out in full.

**Replace with:** A `Set(ref bool field, bool value, [CallerMemberName] string? name = null)` helper like the one in Models/KeyValue.cs:27-33, with each property as one-line get and set.

**Checker's note:** Three 10-line properties become three lines plus a small helper; notifications are the same.

**Also touches:** src/Ghostman.Core/Models/KeyValue.cs:27

### 78. src/Ghostman.Server/LegalPages.cs, lines 14-96

**Done in:** `b4dff18`

**What:** Two identical nav arms selected by a siblingSlug parameter, three copies of the heading branch, and two list flags that can never both be set.

**Replace with:** Make nav one constant and drop siblingSlug. Headings: `var h = line.TakeWhile(ch => ch == '#').Count(); if (h is >= 1 and <= 3 && line.Length > h && line[h] == ' ') { CloseLists(); body.AppendLine($"<h{h}>{Inline(line[(h + 1)..])}</h{h}>"); continue; }`. Lists: one `string? list` ("ul"/"ol"/null) in place of inUl/inOl.

**Checker's note:** Recounted about 19. The two nav arms are the same string, and MarkdownToHtml has one caller and no direct test.

### 79. src/Ghostman.Server/PgSharedStore.cs, lines 432-450

**Done in:** `e65194f`

**What:** GetAudit and its AuditRecord type are never called.

**Replace with:** nothing

**Checker's note:** No caller in src or tests; tests read the audit table with their own SQL.

### 80. src/Ghostman.Core/Ai/IAiClient.cs, lines 82-90

**Done in:** `3645bec`

**What:** IAiClient.GenerateTestsAsync only forwards to GenerateRequestTestsAsync with instructions set to null.

**Replace with:** The one caller, GeminiViewModel:348, calls aiClient.GenerateRequestTestsAsync(tab.Editor.Request, response, null, settings, ct).

**Checker's correction:** One caller, which already checks for null. ADR 0093 lists GenerateTestsAsync as one of AiClient's 7 tasks and must be amended; the fake loses 2 lines plus a blank.

**Also touches:** src/Ghostman.Core/Ai/IAiClient.cs:16, src/Ghostman.Presentation/ViewModels/GeminiViewModel.cs:348, tests/Ghostman.Presentation.Tests/MultiProviderAiViewModelTests.cs

### 81. src/Ghostman.Core/Mock/MockMatcher.cs, lines 100-294

**Done in:** `65c7395`

**What:** Match has a queryParams parameter that no caller passes, with a MergeQuery helper only for it, and GetHeader rescans a header dictionary that already ignores case.

**Replace with:** Use the query from SplitPathAndQuery directly, and headers.GetValueOrDefault(ResponseNameHeader) and headers.GetValueOrDefault(ResponseCodeHeader).

**Checker's note:** No caller passes queryParams, and the server's header dictionary ignores case.

**Also touches:** src/Ghostman.Core/Mock/MockServer.cs:161

### 82. src/Ghostman.Desktop/Views/BracketHighlightRenderer.cs, lines 109-122

**Done in:** `9db9d4d`

**What:** The control-then-application theme brush lookup is written out in three classes, twice inside this Draw method.

**Replace with:** Make SpanColorizer.ResolveBrush's body a static `ResolveBrush(Control? element, string key)`. Draw becomes `var brush = SpanColorizer.ResolveBrush(editor, "MatchBrush") ?? Brushes.Yellow;` plus the same for BorderBrushX, and VariableTextBox.ResolveBrush becomes a one-line call.

**Checker's note:** The three lookups use the same theme choice, order and fallback. A static overload beside the instance ResolveBrush(string) is valid C#.

**Also touches:** src/Ghostman.Desktop/Views/SpanColorizer.cs:53, src/Ghostman.Desktop/Views/VariableTextBox.cs:239

### 83. src/Ghostman.Presentation/ViewModels/CollectionsViewModel.cs, lines 148-180

**Done in:** `0216292`

**What:** RequestMockServer, RequestDocumentation and RequestAiTests branch on the type of the selection and then do the same thing in both branches.

**Replace with:** void RequestDocumentation(bool autoGenerate) { if (Selected is { } s && OwnerOf(s) is { } owner) DocumentationRequested?.Invoke(owner, s, autoGenerate); } and the same shape for the other two.

**Checker's note:** OwnerOf covers all three types and returns null for others.

**What changes:** The mock server command does nothing for a selected collection that is no longer in the list.

**Also touches:** src/Ghostman.Presentation/ViewModels/CollectionsViewModel.cs:274-280

### 84. src/Ghostman.Presentation/ViewModels/SaveRequestViewModel.cs, lines 67-74

**Done in:** `7257db8`

**What:** CanSave repeats the rule that Validate expresses as error texts, and no view binds it.

**Replace with:** Drop CanSave and its three \[NotifyPropertyChangedFor\]; Validate ends with `return NameError == "" && CollectionError == "";`.

**Checker's note:** SaveRequestDialog uses only Validate(), and the conditions are exact negations.

**Also touches:** src/Ghostman.Presentation/ViewModels/SaveRequestViewModel.cs:16, src/Ghostman.Presentation/ViewModels/SaveRequestViewModel.cs:20, src/Ghostman.Presentation/ViewModels/SaveRequestViewModel.cs:25, tests/Ghostman.Presentation.Tests/SaveRequestViewModelTests.cs:23-54

### 85. src/Ghostman.Core/Http/BodyHighlighter.cs, lines 49-65

**Done in:** `13d5efc`

**What:** AddValue is a second copy of JsonHighlighter.AddStringParts.

**Replace with:** Make JsonHighlighter.AddStringParts internal and call it with JsonTokenKind.String.

**Checker's note:** The two methods are identical apart from the fixed token kind; pass c.Index and c.Index + c.Length.

**Also touches:** src/Ghostman.Core/Http/JsonHighlighter.cs:69

### 86. src/Ghostman.Desktop/Views/MessageDialog.cs, lines 19-66

**Done in:** `72120b7`

**What:** Two constructors repeat the same window set-up and button building for two answer types.

**Replace with:** One set-up constructor and one `Add(string text, object? result, bool isDefault = false, bool isCancel = false, string? name = null)`, storing `object? answer`; ShowNewerVersion returns `dialog.answer as NewerVersionChoice? ?? NewerVersionChoice.Continue`

**Checker's correction:** The replacement works, but the shared constructor and three Add calls bring lines back, so about 18 are saved. Test the answer with 'is true' and 'as bool?' once it is an object.

**Also touches:** src/Ghostman.Desktop/App.axaml.cs:64, tests/Ghostman.Desktop.Tests/MainWindowShellTests.cs:75

### 87. src/Ghostman.Desktop/Views/DialogWindow.cs, lines 1-63

**Done in:** `e43c746`

**What:** Every code-built dialog sets the same background binding, and two dialogs override Esc although their Close button is already IsCancel.

**Replace with:** `this[!BackgroundProperty] = this.GetResourceObservable("WindowBackground").ToBinding();` once in the DialogWindow constructor; delete the two Esc overrides

**Checker's note:** Button's cancel handler is on the window root for Esc (checked in the DLL), so both overrides are redundant; BrowserEngineHandler.cs:231 has the same background line. Two of the background lines go anyway with ids 195 and 206.

**Also touches:** src/Ghostman.Desktop/Views/VariablesDialog.cs:18,43-47, src/Ghostman.Desktop/Views/ShareDialog.axaml.cs:29-33, src/Ghostman.Desktop/Views/SaveRequestDialog.cs:33, src/Ghostman.Desktop/Views/TextPromptDialog.cs:27, src/Ghostman.Desktop/Views/MessageDialog.cs:26,47, src/Ghostman.Desktop/Views/CodeDialog.cs:23

### 88. src/Ghostman.Core/Ai/AiProviderFactory.cs, lines 162-193

**Done in:** `5d95fbf`

**What:** OpenAI, Ollama and the custom URL provider are three near-identical constructor calls.

**Replace with:** One case, AiProviderKind.OpenAi or AiProviderKind.Ollama or AiProviderKind.OpenAiCompatible =\> new OpenAiCompatibleProvider(kind, descriptor.DisplayName, http, apiKey, baseUrl, model, descriptor.RequiresApiKey, descriptor.DefaultModels), with var baseUrl = string.IsNullOrWhiteSpace(config?.BaseUrl) ? descriptor.DefaultBaseUrl : config.BaseUrl; used by the Gemini and Anthropic cases too.

**Checker's note:** Descriptor values match what each case passes, and NormalizeEndpoint treats null and empty alike.

### 89. src/Ghostman.Desktop/Automation/UiAutomationDriver.cs, lines 97-153

**Done in:** `9e8d7c0`

**What:** Invoke repeats "run the Command, or raise Click" for ToggleButton, Button and MenuItem.

**Replace with:** `static bool Press<T>(T c, RoutedEvent click) where T : Interactive, ICommandSource { if (c.Command is not { } cmd) c.RaiseEvent(new RoutedEventArgs(click)); else if (cmd.CanExecute(c.CommandParameter)) cmd.Execute(c.CommandParameter); return true; }`. The three cases then return Press(...), with the toggle flipping IsChecked first.

**Checker's note:** Checked in the 11.3.23 DLL: Button (so ToggleButton) and MenuItem implement ICommandSource with Command and CommandParameter. Not compiled.

### 90. src/Ghostman.Core/Grpc/GrpcCaller.cs, lines 28-56

**Done in:** `850f0d1`

**What:** GrpcCaller.InvokeAsync, with GrpcResult.Messages, the Failed helper and FinishAsync's messages parameter, is used only by tests.

**Replace with:** nothing in src; tests get a helper of about 10 lines that drives Start, SendAsync, CompleteAsync, ReadAllAsync and FinishAsync, as the view model does. SendBytesAsync can then fold into SendAsync.

**Checker's correction:** Only tests use it, but the test helper must also turn encode and setup errors into InvalidArgument, or two tests change, so it is nearer 20 lines. ADR 0080 names InvokeAsync and must be amended; BL-31 (gRPC in the runner) may want it.

**Also touches:** src/Ghostman.Core/Grpc/GrpcCaller.cs:17, src/Ghostman.Core/Grpc/GrpcCaller.cs:127, src/Ghostman.Core/Grpc/GrpcCaller.cs:150, src/Ghostman.Presentation/ViewModels/GrpcViewModel.cs:239, tests/Ghostman.Core.Tests/GrpcCallTests.cs:39

### 91. src/Ghostman.Core/Http/RequestExecutor.cs, lines 363-381

**Done in:** `44655e9`

**What:** FormatHeaders uses a StringBuilder and a nested function for a one-line join.

**Replace with:** string.Join('\n', responseHeaders.Concat(contentHeaders).SelectMany(h =\> h.Value.Select(v =\> \$"{h.Key}: {v}")))

**Checker's note:** Same order and text; GraphQLSubscription line 250 also calls FormatHeaders, so keep the method.

**Also touches:** src/Ghostman.Core/GraphQL/GraphQLSubscription.cs:92

### 92. src/Ghostman.Core/Grpc/DynamicProtoCodec.cs, lines 179-250

**Done in:** `45a9542`

**What:** MapKeyAsJson, Floating and the non-finite number cases spell out what the JSON and number APIs do.

**Replace with:** MapKeyAsJson: JsonSerializer.SerializeToElement of the key. Floating: `JsonValueKind.String when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d`, which reads NaN, Infinity and -Infinity. Lines 373-375: one !double.IsFinite(d) case with invariant ToString. Lines 89-90: merge the equal arms.

**Checker's correction:** MapKeyAsJson must keep its bool-key check and return a JSON bool for bool keys. The finding's behaviour note is wrong: 'nan' and 'infinity' are already accepted today by the TryParse arm. Not compiled.

**Also touches:** src/Ghostman.Core/Grpc/DynamicProtoCodec.cs:89, src/Ghostman.Core/Grpc/DynamicProtoCodec.cs:373

### 93. src/Ghostman.Server/PgSharedStore.cs, lines 422-430

**Done in:** `ec38021`

**What:** Fifteen callers fetch the user id only to hand it to Audit, and Audit repeats the null-to-DBNull mapping the command builder already does.

**Replace with:** Overload `static async Task Audit(NpgsqlConnection c, NpgsqlTransaction tx, User user, Guid? scopeId, string action, CancellationToken ct, object detail) => await Audit(c, tx, await UserId(c, tx, user, ct), scopeId, action, ct, detail);` and a body of one Exec passing ("uid", userId), ("scope", scopeId), ("action", action), ("detail", JsonSerializer.Serialize(detail)).

**Checker's correction:** The new User overload makes the call at PgSharedStore:878 ambiguous (Audit(c, tx, null, null, ...)), so it needs (Guid?)null. The 15 callers are right; the net saving is about 17.

**Also touches:** src/Ghostman.Server/PgSharedStore.cs:145, src/Ghostman.Server/PgSharedStore.cs:1011, src/Ghostman.Server/PgSharedStore.cs:1240

### 94. src/Ghostman.Server/SharedStore.cs, lines 42-116

**Done in:** `48d1392`

**What:** Five hand-written Copy methods list every property of small data classes.

**Replace with:** Declare Person, Shared, TeamMemberRecord, TeamInvitationRecord, CollectionTeamShareRecord and TeamRecord as `record` and use `with`: `Members = Members.Select(m => m with { }).ToList()`. Shared.Copy and TeamRecord.Copy stay as `this with { ...the collections... }`.

**Checker's note:** Every copied property is covered, and value equality stays correct because emails are unique per collection or team.

**Also touches:** src/Ghostman.Server/SharedStore.cs:66, src/Ghostman.Server/SharedStore.cs:79, src/Ghostman.Server/SharedStore.cs:92, src/Ghostman.Server/SharedStore.cs:109

### 95. src/Ghostman.Core/Mock/MockMatcher.cs, lines 204-259

**Done in:** `3d303e0`

**What:** SplitPathAndQuery splits a URL and its query string by hand, and ParseRequestUrl strips the fragment a second time before calling it.

**Replace with:** QueryParams.SplitUrl and QueryParams.Parse (src/Ghostman.Core/Http/QueryParams.cs): var (path, q, \_) = QueryParams.SplitUrl(raw); foreach (var (k, v) in QueryParams.Parse(q)) query\[Uri.UnescapeDataString(k)\] = Uri.UnescapeDataString(v);

**Checker's note:** Same splitting rules; decoding stays with the caller. The extra trim has no effect on a raw request target.

**Also touches:** src/Ghostman.Core/Http/QueryParams.cs:16, src/Ghostman.Core/Http/QueryParams.cs:27

### 96. src/Ghostman.Core/Http/AuthSigner.cs, lines 108-121

**Done in:** `b27dc6c`

**What:** Rfc5849Encode is a hand-written RFC 3986 percent-encoder, and Hex lowercases after converting.

**Replace with:** Uri.EscapeDataString, and Convert.ToHexStringLower.

**Checker's correction:** Run on 200,000 random strings: Uri.EscapeDataString gives the same output, lone surrogates included, and ToHexStringLower matches. Rfc5849Encode returns an empty string for null while EscapeDataString throws, so add ?? "" for the consumer and token secrets and the consumer key if a null from the data file must stay harmless.

**What changes:** Without the ?? "", a null OAuth 1.0 key or secret throws instead of signing as empty.

**Also touches:** src/Ghostman.Core/Http/AuthSigner.cs:464, src/Ghostman.Core/GraphQL/GraphQLPayload.cs:50

### 97. src/Ghostman.Desktop/Views/AuthEditor.cs, lines 238-252

**Done in:** `869fb87`

**What:** AuthTypeName is a second copy of the auth type display names.

**Replace with:** RequestEditorViewModel.AuthTypeName (src/Ghostman.Presentation/ViewModels/RequestEditorViewModel.cs:427), made public with an added `AuthType.Inherit => "Inherit auth from parent"` arm. AuthEditor already calls AuthTypes and AuthTypeDescription on that class.

**Checker's note:** Ten arms are identical and the view model's one caller never passes Inherit, so the added arm is safe.

**Also touches:** src/Ghostman.Presentation/ViewModels/RequestEditorViewModel.cs:427, src/Ghostman.Desktop/Views/AuthEditor.cs:90

### 98. src/Ghostman.Presentation/ViewModels/VariablesViewModel.cs, lines 37-47

**Done in:** `cf95249`

**What:** HasActiveEnvironment and HasCollectionScope are bound nowhere, and GlobalVars only re-exposes Globals.

**Replace with:** nothing for the first two; bind SidebarView.axaml:80 to Variables.Globals

**Checker's note:** The two flags are used only in VariablesViewModelTests, and GlobalVars has one binding, SidebarView.axaml:80. The tests' GlobalVars asserts move to Globals and its name assert goes.

**Also touches:** src/Ghostman.Desktop/Views/SidebarView.axaml:80, tests/Ghostman.Presentation.Tests/VariablesViewModelTests.cs:34

### 99. src/Ghostman.Presentation/ViewModels/GraphQLViewModel.cs, lines 304-314

**Done in:** `abe4c91`

**What:** The code that flattens expanded tree nodes into rows is written in both GraphQLViewModel and ResponseViewModel.

**Replace with:** Let ResponseViewModel.SyncRows do the flattening: SyncRows\<T\>(ObservableCollection\<T\> shown, IEnumerable\<T\> roots, Func\<T, IEnumerable\<T\>\> children). Both callers become one line: void RefreshRows() =\> ResponseViewModel.SyncRows(Rows, roots, n =\> n.IsExpanded ? n.Children : \[\]);

**Checker's note:** Both Children types are enumerable, and lazy GraphQL children are still read only when a node is expanded.

**Also touches:** src/Ghostman.Presentation/ViewModels/ResponseViewModel.cs:552-574

### 100. src/Ghostman.Presentation/ViewModels/RequestTabViewModel.cs, lines 209-227

**Done in:** `c17375c`

**What:** Four PropertyChanged handlers do nothing but call RaiseTitle.

**Replace with:** One handler used for all four: void OnTitleSourceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName is nameof(ParentSettingsViewModel.Name) or nameof(DocumentationViewModel.TargetName) or nameof(MockServerViewModel.IsRunning) or "" or null) RaiseTitle(); }

**Checker's note:** The handlers only filter names before RaiseTitle.

**What changes:** Tab titles are announced a little more often with the same text.

**Also touches:** src/Ghostman.Presentation/ViewModels/RequestTabViewModel.cs:51-54, src/Ghostman.Presentation/ViewModels/RequestTabViewModel.cs:236-261

### 101. src/Ghostman.Core/Http/ResponseFile.cs, lines 15-18

**Done in:** `c5c3213`

**What:** Write is used only by a test, and WriteText has one caller that has a file system to write with.

**Replace with:** nothing for Write; MainViewModel.cs:926 calls its injected fileSystem.WriteAllTextAsync, as the documentation export does.

**Checker's correction:** Call fileSystem.WriteAllText, not WriteAllTextAsync: MainViewModelTests 479, 512 and 587 run Execute(null) and read the file or notice at once, so an async write would race.

**Also touches:** src/Ghostman.Presentation/ViewModels/MainViewModel.cs:926, tests/Ghostman.Core.Tests/ResponseSavingTests.cs:82

### 102. src/Ghostman.Server/TeamRbac.cs, lines 1-243

**Done in:** `664db9c`

**What:** The Casbin.NET policy engine is used only to ask whether a string is in a fixed list; drop the engine, both model texts, both enforcer builders and the package.

**Replace with:** Role tables as Dictionary\<string, string\[\]\> (OrdinalIgnoreCase) holding "obj:act" strings. ResolveTeamPermissions(role, custom) =\> BuiltIn.TryGetValue(role ?? "", out var b) ? b : custom?.TryGetValue(role ?? "", out var c) == true ? BuiltIn\["owner"\].Where(p =\> AssignableCustomPermissions.Contains(p) && c.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList() : \[\]. EnforceTeam = ResolveTeamPermissions(...).Contains(\$"{obj}:{act}"). Same one-line pair for collections. Keep UserKey, AssignableCustomPermissions, BuiltInTeamRoles and ListTeamRoles. Remove the PackageReference at Ghostman.Server.csproj:11.

**Checker's correction:** ADR 0074 (accepted) still requires it: decision 1 approves Casbin.NET, decision 2 its model, and decision 4 says enforcement goes through Casbin Enforce. Without a superseding ADR only the second collection enforcer can go (ResolveCollectionPermissions can use the existing CollectionEnforcer); with one, the table version gives the same answers by reading and saves about 190 lines, provided blank and invited roles stay denied.

**Also touches:** src/Ghostman.Server/Ghostman.Server.csproj:11, src/Ghostman.Server/SharedStore.cs:172, src/Ghostman.Server/SharedStore.cs:359, src/Ghostman.Server/SharedStore.cs:1261, src/Ghostman.Server/PgSharedStore.cs:120, src/Ghostman.Server/PgSharedStore.cs:340, src/Ghostman.Server/StoreRules.cs:196, src/Ghostman.Server/StoreRules.cs:207

### 103. src/Ghostman.Desktop/Views/SpanColorizer.cs, lines 22-114

**Done in:** `6709e64`

**What:** Two pass-through properties have backing fields, and ColorizeLine checks ranges that its later `to <= from` tests already cover.

**Replace with:** `public ColouredText? ColouredText { get; set; }` and `public TextSpan? HighlightSpan { get; set; }`; drop line 83 and the `if (hEnd > lineStart && hStart < lineEnd)` wrapper at 102.

**Checker's note:** The later to \<= from tests cover both removed range checks. Recounted at 14 lines.

### 104. src/Ghostman.Presentation/ViewModels/TeamsViewModel.cs, lines 260-278

**Done in:** `8d9017d`

**What:** Teams carries its own copy of the sign-in and move-to-profile guard (SignedIn, IsMoving, the try/finally) that SharingMembershipViewModel already has.

**Replace with:** Pass SharingMembershipViewModel.SignInHereAsync (made internal) to the TeamsViewModel constructor as Func\<Task\<bool\>\> signInHere; SignInHereAsync starts with if (!await signInHere()) return; and keeps its three follow-up calls. SharingViewModel.SyncAsync then checks only Membership.IsMoving, and MainViewModel:81 goes.

**Checker's note:** The guards are the same and TeamsViewModel.IsMoving is read only at SharingViewModel:148. Ten direct TeamsViewModel constructions in tests need the extra argument.

**Also touches:** src/Ghostman.Presentation/ViewModels/SharingMembershipViewModel.cs:244, src/Ghostman.Presentation/ViewModels/MainViewModel.cs:81, src/Ghostman.Presentation/ViewModels/SharingViewModel.cs:68, src/Ghostman.Presentation/ViewModels/SharingViewModel.cs:148, tests/Ghostman.Presentation.Tests/AccountViewModelTests.cs:448

### 105. src/Ghostman.Core/Sharing/HttpSharingClient.cs, lines 79-101

**Done in:** `fe568ba`

**What:** The PullScope/PushScope/ReceiptScope trio is a line-for-line copy of Pull/Push/Receipt with 'v1/scopes' in place of 'v1/collections'.

**Replace with:** Delete the trio here and on ISharingClient; WorkspaceScope and SharingViewModel.cs:286 call PullAsync, PushAsync and ReceiptAsync with the workspace id. If the /v1/scopes path should stay, one private helper per call taking the base path saves about 14 lines instead.

**Checker's correction:** ADR 0054 decision 1 names /v1/scopes and the PullScope/PushScope/ReceiptScope client methods, so removing them needs an ADR change. Keep the methods and path and share one private helper per call taking the base path: about 14 lines.

**Also touches:** src/Ghostman.Core/Sharing/ISharingClient.cs:110, src/Ghostman.Core/Sharing/WorkspaceSync.cs:290, src/Ghostman.Presentation/ViewModels/SharingViewModel.cs:286, tests/Ghostman.Core.Tests/WorkspaceSyncTests.cs:16, tests/Ghostman.Core.Tests/SharingHttpTests.cs:693

### 106. src/Ghostman.Core/Storage/JsonAppDataStore.cs, lines 34-43

**Done in:** `8cf519e`

**What:** A hand-made 'ask for the key once' cache is written out identically in two stores.

**Replace with:** readonly Lazy\<SecretCipher?\> cipher = new(() =\> keys.Key() is { Length: 32 } key ? new(key) : null); and cipher.Value at the call sites, in both classes (System.Lazy\<T\>).

**Checker's note:** Neither key store lets its expected errors out of Key(): DPAPI returns null on I/O, access and crypto errors, and OsKeyStore returns null on lookup errors. Lazy keeps the ask-once behaviour.

**What changes:** Only if Key() threw something unexpected: every later use would throw again instead of returning no key.

**Also touches:** src/Ghostman.Core/Storage/CookieJarStore.cs:16

### 107. src/Ghostman.Core/Http/AuthSigner.cs, lines 440-454

**Done in:** `58b6200`

**What:** ParseQueryPairs, and the form loop in CurlImporter, split key=value pairs again although QueryParams.Parse does it.

**Replace with:** QueryParams.Parse(query.TrimStart('?')) with Uri.UnescapeDataString(x.Replace('+', ' ')) on each part; in CurlImporter.SetData, foreach over QueryParams.Parse(body). PostmanImporter.AddQueryString (136-146) can use the same call to save a few more lines.

**Checker's correction:** Same result in both places, since CurlImporter has already checked that every pair is non-empty with '='. Recount: about 11 lines in AuthSigner and 3 in CurlImporter.

**Also touches:** src/Ghostman.Core/Http/QueryParams.cs:26, src/Ghostman.Core/Http/AuthSigner.cs:63, src/Ghostman.Core/Http/CurlImporter.cs:169, src/Ghostman.Core/Postman/PostmanImporter.cs:136

### 108. src/Ghostman.Presentation/ViewModels/VariablesViewModel.cs, lines 71-82

**Done in:** `5450857`

**What:** VariablesViewModel subscribes to the active environment's Name change although EnvironmentsViewModel already watches the same event on the same object.

**Replace with:** In EnvironmentsViewModel.OnSelectedPropertyChanged, also call VariablesChanged?.Invoke() when Name changes; delete watchedEnvironment, UpdateWatchedEnvironment and OnEnvironmentPropertyChanged.

**Checker's note:** VariablesViewModel is the only subscriber of EnvironmentsViewModel.VariablesChanged; VariableTextBox and MainViewModel listen to the event of VariablesViewModel.

**Also touches:** src/Ghostman.Presentation/ViewModels/EnvironmentsViewModel.cs:82

### 109. src/Ghostman.Presentation/ViewModels/GeminiViewModel.cs, lines 85-114

**Done in:** `82ddebb`

**What:** HasApiKey in three view models is bound nowhere; RequiresApiKey exists only for it, and HasTestStatus only for TestFailed.

**Replace with:** nothing; TestFailed =\> !string.IsNullOrWhiteSpace(TestStatusText) && !TestSucceeded

**Checker's note:** No use outside declarations and notifications in C#, .axaml or tests. Do it before 51 and 54.

**Also touches:** src/Ghostman.Presentation/ViewModels/DocumentationViewModel.cs:82, src/Ghostman.Presentation/ViewModels/DocumentationViewModel.cs:116, src/Ghostman.Presentation/ViewModels/AiTestRunnerViewModel.cs:152, src/Ghostman.Presentation/ViewModels/AiTestRunnerViewModel.cs:200

### 110. src/Ghostman.Server/ServerApp.cs, lines 513-514

**Done in:** `c35267a`

**What:** POST /{id}/push is a second route for POST /{id}/changes.

**Replace with:** nothing

**Checker's note:** No client at any release tag or in Core's history called /push, and ADRs 0049 and 0054 do not mention it. ServerExceptionHandlerTests:39, 63 and SharingHttpTests:737 must switch to /changes.

**What changes:** POST to /push answers 404.

**Also touches:** tests/Ghostman.Core.Tests/SharingHttpTests.cs:643, tests/Ghostman.Core.Tests/ServerExceptionHandlerTests.cs:39

### 111. src/Ghostman.Desktop/Views/SettingsView.axaml, lines 76-575

**Done in:** `0c62637`

**What:** 32 settings rows each repeat the same Border.row \> DockPanel \> StackPanel(name, help) wrapper, and the row styles are declared twice.

**Replace with:** One `SettingRow : HeaderedContentControl` with a `Help` styled property and one template in Themes/Styles.axaml, plus a `.below` variant for stacked rows: `<views:SettingRow Header="Follow redirects" Help="..."><ToggleSwitch .../></views:SettingRow>`

**Checker's correction:** Avalonia's TextBlock automation peer leaves template TextBlocks out of the control view (checked in the 11.3.23 DLL), so a templated SettingRow would hide each name and help text from screen readers; the UI driver would also find the row by name before its switch. The safe part is one shared copy of the row, name and help styles in Styles.axaml, which saves 13 lines.

**Also touches:** src/Ghostman.Desktop/Views/RequestWorkspaceView.axaml:439-543, tests/Ghostman.Desktop.Tests/UpdateUiTests.cs:47

### 112. src/Ghostman.Core/Http/JsonTreeBuilder.cs, lines 35-66

**Done in:** `b38854a`

**What:** The object and array branches do the same work twice, and lines 11-13 hold a comment for code that is gone.

**Replace with:** One branch over a sequence of (label, element) pairs taken from EnumerateObject or EnumerateArray; delete the orphan comment.

**Checker's correction:** The branches do merge, but the pair sequence and shared branch take about 12 of the present 21 lines, so 9 plus the 3 comment lines are saved.

**Also touches:** src/Ghostman.Core/Http/JsonTreeBuilder.cs:11

### 113. src/Ghostman.Core/Grpc/GrpcCaller.cs, lines 134-148

**Done in:** `13e2b3b`

**What:** GrpcCall declares fields and a constructor that only copies its arguments into them.

**Replace with:** A primary constructor on GrpcCall.

**Checker's note:** All four parameter types are public, so the primary constructor compiles.

**What changes:** The GrpcCall constructor becomes public.

### 114. src/Ghostman.Server/StoreRules.cs, lines 196-207

**Done in:** `e23152b`

**What:** The rules for assigning a team role on invite and for changing a member's role are written out in full in both stores.

**Replace with:** Two StoreRules methods, CheckInviteRole(user, teamId, myRole, role, customRoles) and CheckRoleChange(user, teamId, myRole, targetRole, role, customRoles), called by both stores.

**Checker's correction:** The rules, order and messages match in both stores, but the two shared methods cost about 30 lines, so the net saving is about 12, not 22. Loading custom roles before the owner check in the PostgreSQL store changes nothing visible.

**Also touches:** src/Ghostman.Server/SharedStore.cs:944, src/Ghostman.Server/SharedStore.cs:985, src/Ghostman.Server/PgSharedStore.cs:970, src/Ghostman.Server/PgSharedStore.cs:1013

### 115. src/Ghostman.Server/Program.cs, lines 40-66

**Done in:** `f087b97`

**What:** The backup and restore commands are the same block twice, differing only in words and the method called.

**Replace with:** if (args is \[var cmd, ..\] && cmd.ToLowerInvariant() is "backup" or "restore") handled in one block: one usage check using cmd, one start line, `await (isBackup ? store.Backup(file) : store.Restore(file));`, one completion line.

**Checker's note:** Same structure in both blocks; estimate of 12 for a version that keeps both wordings.

**Also touches:** src/Ghostman.Server/Program.cs:54

### 116. packaging/windows/ghostman.iss, lines 5-16

**Done in:** `ace0e33`

**What:** Default values for four defines that every caller passes.

**Replace with:** nothing

**Checker's note:** Both workflows and the documented command pass all four values.

**What changes:** Running iscc without the defines gives a compiler error instead of an installer labelled 1.0.0.

**Also touches:** .github/workflows/release.yml:65, .github/workflows/cross-platform-qa.yml:85

### 117. src/Ghostman.Core/Ai/IAiProvider.cs, lines 35-41

**Done in:** `d1790e9`

**What:** IAiProviderFactory has one implementation and no test fake, its SupportedProviders returns a static list, and the getEnv argument of ResolveApiKey is never passed.

**Replace with:** Use AiProviderFactory directly in AiClient, GeminiViewModel, MainViewModel and Shell. GeminiViewModel.Providers becomes AiProviderFactory.Catalog. ResolveApiKey uses the constructor's getEnv.

**Checker's note:** One implementation, no fake, and no caller passes getEnv to ResolveApiKey.

**Also touches:** src/Ghostman.Core/Ai/AiProviderFactory.cs:116, src/Ghostman.Core/Ai/AiProviderFactory.cs:122, src/Ghostman.Core/Ai/IAiClient.cs:67, src/Ghostman.Presentation/ViewModels/GeminiViewModel.cs:88, src/Ghostman.Presentation/ViewModels/MainViewModel.cs:34, src/Ghostman.Desktop/Shell.cs:123

### 118. src/Ghostman.Desktop/Automation/UiAutomationDriver.cs, lines 236-245

**Done in:** `89435b0`

**What:** The KeyStep.Text field and the SendKeys branch that reads it can never run.

**Replace with:** nothing; remove the fourth record field and its null arguments

**Checker's note:** All five KeyStep constructions pass null for Text, so the branch cannot run.

**Also touches:** src/Ghostman.Desktop/Automation/UiAutomationDriver.cs:479

### 119. src/Ghostman.Desktop/Views/CodeEditor.cs, lines 501-510

**Done in:** `03f98c3`

**What:** CodeEditor.GetRectFromCharacterIndex has no caller.

**Replace with:** nothing

**Checker's note:** No src or test use of the CodeEditor version; the other uses are VariableTextBox's own method.

### 120. src/Ghostman.Presentation/ViewModels/AiTestRunnerViewModel.cs, lines 11-24

**Done in:** `b1026d4`

**What:** AiTestRunnerRequestItem is a copy of RunnerRequestItem plus HasTests and NotifyTestsChanged.

**Replace with:** Add HasTests and NotifyTestsChanged() to RunnerRequestItem in CollectionRunnerViewModel.cs and use that class in both runners; change the x:DataType at AiTestRunnerView.axaml:112.

**Checker's note:** The copied class adds only HasTests and NotifyTestsChanged, which can sit on the shared type.

**Also touches:** src/Ghostman.Presentation/ViewModels/CollectionRunnerViewModel.cs:9, src/Ghostman.Desktop/Views/AiTestRunnerView.axaml:112

### 121. src/Ghostman.Core/Http/OAuth2TokenClient.cs, lines 26-42

**Done in:** `af0ce40`

**What:** OAuth2TokenClientService only forwards to a static class that has its own fallback HttpClient.

**Replace with:** Move the body of RequestTokenAsync into OAuth2TokenClientService and drop the static class and `http ?? new HttpClient()`. The two fallback callers go too: MainViewModel.cs:794 and AuthEditor.cs:351.

**Checker's correction:** Merge the static class into the service, but the null cases need an answer: 50 or so test constructions pass no client, and AuthEditor may have no handler. Keep a default service or a plain message there; AuthTypesTests must use the service.

**Also touches:** src/Ghostman.Core/Http/OAuth2TokenClient.cs:137, src/Ghostman.Presentation/ViewModels/MainViewModel.cs:792, src/Ghostman.Desktop/Views/AuthEditor.cs:349, tests/Ghostman.Core.Tests/AuthTypesTests.cs:159

### 122. src/Ghostman.Core/Http/RequestBuilder.cs, lines 145-166

**Done in:** `4813302`

**What:** Header name and value checks are index loops with a helper per step.

**Replace with:** Name: ``name.All(c => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c))`` inline. Value: `value.AsSpan().ContainsAny('\r', '\n')` and `!Ascii.IsValid(value)`, each throwing its current message.

**Checker's note:** Same inputs refused, same messages.

**What changes:** A value with both faults reports the line break first.

### 123. src/Ghostman.Server/ServerApp.cs, lines 586-608

**Done in:** `2ce9ba7`

**What:** ResolveRateLimitPartitionKey nests four ifs to reach one return value.

**Replace with:** `if (p.Identity?.IsAuthenticated == true && p.FindFirstValue("iss") is { Length: > 0 } raw && issuers.FirstOrDefault(i => User.NormIssuer(i.Issuer) == User.NormIssuer(raw)) is { } entry && p.FindFirstValue(entry.SubjectClaim) is { Length: > 0 } subject) return $"user:{User.NormIssuer(raw)}\|{subject}";` followed by the existing IP fallback.

**Checker's note:** Every failed condition reaches the same IP fallback; recounted about 11.

### 124. src/Ghostman.Server/Program.cs, lines 98-126

**Done in:** `e339409`

**What:** --days is parsed by a 13-line loop in one command and by a different one-liner in the next.

**Replace with:** `int Days(int fallback) => new ConfigurationBuilder().AddCommandLine(args[1..]).Build().GetValue("days", fallback);` used by both commands. Keep prune-audit's rule that a value of 0 or less falls back to 365.

**Checker's note:** Checked by running: the provider reads --days N and --days=N and falls back when absent. An unrelated flag placed directly before --days would swallow it, but neither command has one.

**What changes:** A --days value that is not a number stops the command with an error; prune-audit also accepts --days=N.

**Also touches:** src/Ghostman.Server/Program.cs:126

### 125. src/Ghostman.Desktop/appsettings.json, lines 1-9

**Done in:** `a79bf07`

**What:** The shipped appsettings.json repeats the hosted values that are already built into the app.

**Replace with:** SharingConfig.Hosted (src/Ghostman.Core/Sharing/SharingConfig.cs), which LoadOrDefault already falls back to. Also remove the csproj line that copies the file; appsettings.Development.json stays.

**Checker's note:** All five values equal SharingConfig.Hosted and only the csproj line refers to the file. README, handover and ADR 0033 all say sharing.json overrides the built-in values, which the shipped file prevents today.

**What changes:** A sharing.json in the user's Ghostman folder starts to take effect, as documented; anyone with an old file there will switch to that server.

**Also touches:** src/Ghostman.Desktop/Ghostman.Desktop.csproj:37, src/Ghostman.Core/Sharing/SharingConfig.cs:47

### 126. src/Ghostman.Presentation/ViewModels/TeamsViewModel.cs, lines 318-326

**Done in:** `0f15e02`

**What:** UpdateMemberRoleAsync is never called.

**Replace with:** nothing; ApplyMemberRoleAsync (437) is what the UI command uses

**Checker's note:** No caller in src, tests or qa.

**Also touches:** src/Ghostman.Presentation/ViewModels/TeamsViewModel.cs:437

### 127. src/Ghostman.Presentation/ViewModels/TeamsViewModel.cs, lines 414-422

**Done in:** `d60f6c5`

**What:** SyncCollection starts with an all-the-same check that the code below makes redundant.

**Replace with:** nothing

**Checker's note:** The code below already makes no change when the lists match.

### 128. src/Ghostman.Core/Sharing/WorkspaceSync.cs, lines 309-346

**Done in:** `18240b9`

**What:** CollectDirtyChanges repeats the 'remember the hash, add the change' pair five times.

**Replace with:** void Add(ISyncItem i, ItemChange ch) { sent\[i.Id\] = (i, i.ContentHash()); changes.Add(ch); } called once per kind.

**Checker's note:** The five pairs differ only in the ItemChange built.

**Also touches:** src/Ghostman.Core/Sharing/CollectionSync.cs:116

### 129. src/Ghostman.Core/Http/RequestExecutor.cs, lines 388-397

**Done in:** `dff500e`

**What:** Decode has a separate UTF-8 path that strips the byte order mark by hand; the StreamReader below it already does this.

**Replace with:** Keep only the StreamReader path, with `Encoding.GetEncoding(charset?.Trim('"', ' ') ?? "")` inside the existing catch of ArgumentException, falling back to UTF-8.

**Checker's correction:** Run: same output for plain, marked, malformed and empty UTF-8 with every charset spelling tried, because GetEncoding throws ArgumentException for '' and 'utf8'. Recount: 10 lines go, not 8.

**What changes:** A body labelled UTF-8 (or with no charset) that starts with a UTF-16 or UTF-32 byte order mark is decoded by its mark, as the doc comment already says.

### 130. src/Ghostman.Server/SharedStore.cs, lines 447-474

**Done in:** `23f16ff`

**What:** CommitTeams repeats the body of Write, and LoadTeams repeats the read half of Load.

**Replace with:** `static void Write(string? target, byte[] json)` holding the null check and the existing four lines, called with path and TeamsPath; `static Dictionary<string, T> Read<T>(string? file)` used by both loads.

**Checker's note:** Same steps with a different path and type; recounted about 10.

**Also touches:** src/Ghostman.Server/SharedStore.cs:433, src/Ghostman.Server/SharedStore.cs:456

### 131. src/Ghostman.Server/PgSharedStore.cs, lines 622-632

**Done in:** `c5d4412`

**What:** Restore empties 11 tables one by one although the foreign keys cascade.

**Replace with:** `await Exec(c, tx, "delete from teams; delete from scopes; delete from users; delete from audit", ct);`

**Checker's note:** Migrations confirm every cascade; audit has no foreign key and members go with scopes before users. Keep that order (scopes before users).

**Also touches:** src/Ghostman.Server/Migrations/001_initial.sql:1, src/Ghostman.Server/Migrations/007_teams.sql:1

### 132. src/Ghostman.Server/ServerApp.cs, lines 95-97

**Done in:** `737d02b`

**What:** Build has three parameters nobody passes: configureRateLimiting, killSwitch and minClientVersion.

**Replace with:** Delete them with the configureRateLimiting branch (227-232, 245), and read Sync:KillSwitch and Sync:MinClientVersion from configuration only.

**Checker's note:** Parsed every Build call in src and tests: none passes any of the three, by name or position.

**Also touches:** src/Ghostman.Server/ServerApp.cs:141, src/Ghostman.Server/ServerApp.cs:227, src/Ghostman.Server/Program.cs:140

### 133. src/Ghostman.Core/Ai/DocumentationGenerator.cs, lines 227-233

**Done in:** `f6a8ff3`

**What:** CollectRequestsInFolders is a second way to list the requests under a folder.

**Replace with:** CollectionRunner.CollectRequests(collection, folder) at line 54 and CollectionRunner.CollectRequests(collection) in place of lines 84-85.

**Checker's note:** Same order for a folder; no test fixes the order of root requests against folder requests. Needs a using for Ghostman.Core.Scripting.

**What changes:** In a whole collection, root requests are documented after those in folders.

**Also touches:** src/Ghostman.Core/Scripting/CollectionRunner.cs:42

### 134. src/Ghostman.Core/Ai/IAiProvider.cs, line 11

**Done in:** `3c6950c`

**What:** AiCompletionRequest.Model, and the model parameter on all six AiPrompts builders, are never given a value.

**Replace with:** nothing; each provider uses the defaultModel the factory gave it, in place of string.IsNullOrWhiteSpace(request.Model) ? defaultModel : request.Model.Trim().

**Checker's correction:** Never given a value, as stated. ADR 0093 shows AiCompletionRequest with 'string? Model = null', so that listing must be amended.

**Also touches:** src/Ghostman.Core/Ai/AiPrompts.cs:22, src/Ghostman.Core/Ai/AiPrompts.cs:52, src/Ghostman.Core/Ai/AiPrompts.cs:107, src/Ghostman.Core/Ai/AiPrompts.cs:134, src/Ghostman.Core/Ai/AiPrompts.cs:169, src/Ghostman.Core/Ai/AiPrompts.cs:206, src/Ghostman.Core/Ai/AnthropicProvider.cs:53, src/Ghostman.Core/Ai/CliAgentProvider.cs:79, src/Ghostman.Core/Ai/GeminiProvider.cs:42, src/Ghostman.Core/Ai/OpenAiCompatibleProvider.cs:77

### 135. src/Ghostman.Desktop/Views/TreeDragDrop.cs, lines 138-146

**Done in:** `dc4aa2c`

**What:** FindItem hand-writes the walk up the visual tree to the enclosing TreeViewItem.

**Replace with:** Avalonia.VisualTree.VisualExtensions.FindAncestorOfType: `(e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true)` at the three call sites

**Checker's note:** FindAncestorOfType with includeSelf exists in 11.3.23 (checked in the DLL). SidebarView.axaml.cs needs a using for Avalonia.VisualTree.

**Also touches:** src/Ghostman.Desktop/Views/SidebarView.axaml.cs:139

### 136. src/Ghostman.Presentation/ViewModels/VariablesViewModel.cs, lines 146-158

**Done in:** `a36914e`

**What:** Changed() raises 13 property names one by one, which is every computed property on the class.

**Replace with:** OnPropertyChanged(string.Empty); // refresh every binding

**Checker's correction:** Finding 55 already counts three of these notifications (148, 154, 157), so ten lines become one. The name asserts in VariablesViewModelTests must be changed to accept the empty name.

**What changes:** Tests can no longer check which variable property changed.

**Also touches:** tests/Ghostman.Presentation.Tests/VariablesViewModelTests.cs:26

### 137. src/Ghostman.Presentation/ViewModels/TeamsViewModel.cs, lines 393-407

**Done in:** `0c45fb5`

**What:** SameTeam and SameRole spell out null handling that ?. gives, and SameRole never receives null.

**Replace with:** static bool SameTeam(TeamInfo? a, TeamInfo? b) =\> a?.Id == b?.Id && a?.Name == b?.Name && a?.Role == b?.Role && a?.CreatedBy == b?.CreatedBy && SeqEqual(a?.Permissions, b?.Permissions); static bool SameRole(TeamRoleInfo a, TeamRoleInfo b) =\> a.Name == b.Name && a.IsBuiltIn == b.IsBuiltIn && SeqEqual(a.Permissions, b.Permissions);

**Checker's note:** The ?. forms give the same result for null.

### 138. src/Ghostman.Presentation/ViewModels/GrpcViewModel.cs, lines 282-288

**Done in:** `2816798`

**What:** SetStreamOpen is a hand-written version of a generated observable property.

**Replace with:** \[ObservableProperty, NotifyCanExecuteChangedFor(nameof(SendMessageCommand), nameof(EndStreamCommand))\] bool isStreamOpen; callers write IsStreamOpen = true or false

**Checker's note:** The three callers and the bindings keep working.

**What changes:** IsStreamOpen gets a public setter and notifies only on a real change.

**Also touches:** src/Ghostman.Presentation/ViewModels/GrpcViewModel.cs:35, src/Ghostman.Presentation/ViewModels/GrpcViewModel.cs:114, src/Ghostman.Presentation/ViewModels/GrpcViewModel.cs:247, src/Ghostman.Presentation/ViewModels/GrpcViewModel.cs:272, src/Ghostman.Presentation/ViewModels/GrpcViewModel.cs:295

### 139. src/Ghostman.Presentation/ViewModels/ResponseViewModel.cs, lines 160-164

**Done in:** `d49fff2`

**What:** UseRichView, UsePlainBox and RequestEditorViewModel.UseColouredBody are flags no view or test reads.

**Replace with:** nothing

**Checker's note:** No view or test reads the flags. ADR 0061 mentions UsePlainBox and needs updating.

**Also touches:** src/Ghostman.Presentation/ViewModels/ResponseViewModel.cs:513-514, src/Ghostman.Presentation/ViewModels/RequestEditorViewModel.cs:243, src/Ghostman.Presentation/ViewModels/RequestEditorViewModel.cs:254

### 140. src/Ghostman.Server/PgSharedStore.cs, lines 554-605

**Done in:** `d6cb226`

**What:** Backup groups seven child lists into dictionaries by hand and copies each back with TryGetValue.

**Replace with:** Enumerable.ToLookup: `var membersOf = members.ToLookup(m => m.ScopeId, m => m.Member);` and so on, then `foreach (var s in scopes) (s.Members, s.Items, s.Receipts) = (membersOf[s.Id].ToList(), itemsOf[s.Id].ToList(), receiptsOf[s.Id].ToList());`; the same for the four team lists. Calling ToLookup on the query result directly removes the intermediate variables.

**Checker's note:** A lookup gives an empty sequence for a missing key, like today; recounted about 9.

**Also touches:** src/Ghostman.Server/PgSharedStore.cs:595

### 141. src/Ghostman.Desktop/Views/SidebarView.axaml.cs, lines 244-254

**Done in:** `7f30b1b`

**What:** UpdateEmptyStates and its five call sites keep three empty-state panels visible or hidden by hand.

**Replace with:** Bindings: `IsVisible="{Binding !Collections.Items.Count}"`, `IsVisible="{Binding !History.Items.Count}"`, and a MultiBinding on IsFiltering and MatchCount for the filter panel

**Checker's correction:** The filter panel's MultiBinding needs a third input, Collections.Items.Count above 0, or both empty states show together. It takes about 8 lines, so about 9 are saved.

**Also touches:** src/Ghostman.Desktop/Views/SidebarView.axaml:268-310

### 142. src/Ghostman.Presentation/ViewModels/GeminiViewModel.cs, lines 199-209

**Done in:** `4dc7bc1`

**What:** DetectedCliPath repeats the executable lookup in CliAgentProvider.ResolveExecutablePath.

**Replace with:** Make ResolveExecutablePath static, taking the runner, kind and configured path, and call it from both places: DetectedCliPath =\> IsCliProvider ? CliAgentProvider.ResolveExecutablePath(cliRunner, SelectedProvider, ExecutablePath) : null.

**Checker's note:** Same lookup order; the ExecutablePath setter already trims.

**Also touches:** src/Ghostman.Core/Ai/CliAgentProvider.cs:55

### 143. src/Ghostman.Desktop/Views/AuthEditor.cs, lines 222-236

**Done in:** `0b4941c`

**What:** FirstLabel and Label are the same factory with a different top margin.

**Replace with:** `static TextBlock Label(string text, bool isFirst = false) => new() { Text = text, FontWeight = FontWeight.SemiBold, FontSize = 12, Margin = new Thickness(0, isFirst ? 0 : 4, 0, 2) };`, with VarField and ComboField calling Label(label, isFirst)

**Checker's note:** Only the top margin differs and every caller is in this file.

**Also touches:** src/Ghostman.Desktop/Views/AuthEditor.cs:273, src/Ghostman.Desktop/Views/AuthEditor.cs:283

### 144. src/Ghostman.Desktop/Views/VariablesGrid.cs, lines 101-107

**Done in:** `6b3bd47`

**What:** VariablesGrid.Ruled is a copy of KeyValueGrid.Ruled.

**Replace with:** Make KeyValueGrid.Ruled (KeyValueGrid.cs:193) `internal static`, binding with `line.GetResourceObservable("BorderBrushX")`, and call it from VariablesGrid

**Checker's note:** The bodies are identical, and a resource binding on the line itself resolves once the line is attached.

**Also touches:** src/Ghostman.Desktop/Views/KeyValueGrid.cs:193

### 145. src/Ghostman.Presentation/ViewModels/TeamsViewModel.cs, lines 142-144

**Done in:** `7e09c96`

**What:** ActiveTeam is defined and notified but never bound or read by the app.

**Replace with:** nothing; the UI uses ActiveTeamId and ActiveTeamLabel

**Checker's note:** Only two asserts in TeamsViewModelTests read ActiveTeam; ActiveTeamLabel stays covered there.

**Also touches:** tests/Ghostman.Presentation.Tests/TeamsViewModelTests.cs:312

### 146. src/Ghostman.Core/Storage/SafeMove.cs, lines 11-30

**Done in:** `9131bad`

**What:** The same ten-attempt, 50 ms retry loop is written three times.

**Replace with:** public static void Retry(Action action) holding the loop; Over =\> Retry(() =\> File.Move(from, to, overwrite: true)); Folder =\> Retry(() =\> Directory.Move(from, to)); and Profiles calls SafeMove.Retry(() =\> Directory.Delete(folder, recursive: true)).

**Checker's note:** Same limit, filter and delay in all three loops.

**Also touches:** src/Ghostman.Core/Storage/Profiles.cs:151

### 147. src/Ghostman.Presentation/ViewModels/MainViewModel.cs, lines 419-424

**Done in:** `344e242`

**What:** Four one-line methods only call another method: RestoreUi, CaptureUi, NormalizeLayout and CollectionTreeFilter.Refresh.

**Replace with:** Call RestoreUiState(), CaptureUiState() and Core.Models.PaneLayout.Normalize(value) directly, and rename CollectionTreeFilter.RefreshFilter to a public Refresh.

**Checker's note:** Plain forwarding methods.

**Also touches:** src/Ghostman.Presentation/ViewModels/MainViewModel.cs:100, src/Ghostman.Presentation/ViewModels/MainViewModel.cs:190, src/Ghostman.Presentation/ViewModels/MainViewModel.cs:310, src/Ghostman.Presentation/ViewModels/MainViewModel.cs:339, src/Ghostman.Presentation/ViewModels/MainViewModel.cs:535, src/Ghostman.Presentation/ViewModels/CollectionTreeFilter.cs:50

### 148. src/Ghostman.Presentation/ViewModels/MainViewModel.cs, lines 326-327

**Done in:** `91874b4`

**What:** PaneLayoutToggleGlyph and GeminiModels are no longer used by any view.

**Replace with:** nothing

**Checker's note:** Only MainViewModelTests reads the glyph and nothing reads GeminiModels. ADR 0039 mentions the glyph and needs updating.

**Also touches:** src/Ghostman.Presentation/ViewModels/MainViewModel.cs:218, src/Ghostman.Presentation/ViewModels/MainViewModel.cs:316, tests/Ghostman.Presentation.Tests/MainViewModelTests.cs:640

### 149. packaging/linux/build-appimage.sh, lines 29-35

**Done in:** `85eebee` (the macOS script was left as it was)

**What:** Guards that let packaging carry on with a blank or missing icon when the icon tool is absent.

**Replace with:** Call the tool directly: one unguarded convert line in each Linux script, and unguarded sips/iconutil in build-dmg.sh.

**Checker's correction:** Recounted 6 + 2 + 4 lines, and release.yml installs ImageMagick at line 153, not 136. The two Linux scripts (8 lines) are safe; whether sips always reads the .ico is unproven, and an unguarded failure would now break the macOS release, so test that build first.

**What changes:** A machine without the icon tools gets a failed package build instead of a package with a blank or missing icon.

**Also touches:** packaging/linux/build-deb.sh:27, packaging/macos/build-dmg.sh:28

### 150. src/Ghostman.Core/Scripting/IterationDataParser.cs, lines 69-76

**Done in:** `f7683ea`

**What:** The switch that turns a JSON value into text repeats ScriptContextBridge.JsonText.

**Replace with:** dict\[prop.Name\] = ScriptContextBridge.JsonText(prop.Value); with JsonText made internal (src/Ghostman.Core/Scripting/ScriptContextBridge.cs:306).

**Checker's note:** GetRawText gives the same text for true and false.

**Also touches:** src/Ghostman.Core/Scripting/ScriptContextBridge.cs:306

### 151. src/Ghostman.Desktop/Shell.cs, lines 54-57

**Done in:** `98c17d1`

**What:** BrowserHandlerLease exists only so the container disposes the executor's browser handler, and it has to be resolved by hand to work.

**Replace with:** `browser?.Dispose();` in RequestExecutor.Dispose (src/Ghostman.Core/Http/RequestExecutor.cs:62), which the container already calls because the executor is a singleton it creates

**Checker's note:** The container creates the executor and so disposes it, today right after the lease. No other executor shares the handler.

**What changes:** Any disposed RequestExecutor now also disposes the handler set as its Browser.

**Also touches:** src/Ghostman.Desktop/Shell.cs:133, src/Ghostman.Desktop/Shell.cs:172, src/Ghostman.Core/Http/RequestExecutor.cs:62

### 152. src/Ghostman.Presentation/ViewModels/TeamsViewModel.cs, lines 33-37

**Done in:** `cf3f264`

**What:** Some command notifications are raised twice: five attributes on selectedTeam repeat RaiseCapabilities(), and lines 244-245 repeat the attributes on selectedMember.

**Replace with:** nothing

**Checker's note:** RaiseCapabilities() already raises them; keep the attributes at lines 60-61.

**Also touches:** src/Ghostman.Presentation/ViewModels/TeamsViewModel.cs:244, src/Ghostman.Presentation/ViewModels/TeamsViewModel.cs:226

### 153. src/Ghostman.Server/StoreRules.cs, lines 61-67

**Done in:** `722a182`

**What:** StoreRules.IsTombstone is a copy of the Core extension method RemoteItemExtensions.IsTombstone.

**Replace with:** RemoteItemExtensions.IsTombstone in src/Ghostman.Core/Sharing/SyncEngine.cs: item.IsTombstone() at the two calls and .Where(i =\> i.IsTombstone()) at the third.

**Checker's note:** Both test the same five members; the server already uses the Core namespace. Finding 186 is the same.

**Also touches:** src/Ghostman.Core/Sharing/SyncEngine.cs:211, src/Ghostman.Server/SharedStore.cs:332, src/Ghostman.Server/SharedStore.cs:654, src/Ghostman.Server/SharedStore.cs:817

### 154. src/Ghostman.Core/Models/Collection.cs, lines 182-187

**Done in:** `efd6558`

**What:** Collection.ResetIdentity is never called.

**Replace with:** nothing. Alternatively call it from Duplicate() in place of line 280, which would also fix the first item under seen_in_passing.

**Checker's note:** Every ResetIdentity call in src and tests has a Folder or RequestDef receiver, and no interface declares it.

**Also touches:** src/Ghostman.Core/Models/Collection.cs:280

### 155. src/Ghostman.Core/Http/CodeGenerator.cs, lines 150-161

**Done in:** `460cd4e`

**What:** The C# generator has separate branches for a text body and a binary file, and line 75 wraps a join in a helper.

**Replace with:** One branch that picks the content expression by body type; inline Lines.

**Checker's correction:** Body and BinaryFile are never both set, so one branch works. Recount: 12 lines become 7, plus 2 for Lines.

**Also touches:** src/Ghostman.Core/Http/CodeGenerator.cs:75

### 156. src/Ghostman.Core/Scripting/ScriptRunner.cs, lines 92-99

**Done in:** `c55b374`

**What:** The module names are listed twice, once in SupportedModules and again as keys and file names in PreparedModules.

**Replace with:** private static readonly Dictionary\<string, Lazy\<Prepared\<Acornima.Ast.Module\>\>\> PreparedModules = SupportedModules.ToDictionary(n =\> n, n =\> PrepareVendorModule(n + ".js"));

**Checker's note:** SupportedModules is declared first, so static initialisation order holds.

### 157. src/Ghostman.Core/Scripting/ScriptRunner.cs, lines 112-130

**Done in:** `afbb04d`

**What:** The loadedModules dictionary caches modules that the script prelude already caches.

**Replace with:** nothing; return engine.Modules.Import(name).Get("default") directly.

**Checker's note:** The script-side moduleCache returns every loaded module before the C# function is reached.

**Also touches:** src/Ghostman.Core/Scripting/ScriptRunner.cs:188, src/Ghostman.Core/Scripting/ScriptContextBridge.cs:587

### 158. src/Ghostman.Core/Ai/CliAgentProvider.cs, lines 21-39

**Done in:** `8adf889`

**What:** The timeout constructor parameter is never passed, and defaultCommand always equals DefaultCommandFor(kind).

**Replace with:** Pass DefaultTimeout to runner.RunAsync, and set defaultCommand = DefaultCommandFor(kind) in the constructor.

**Checker's note:** No call passes a timeout, and every defaultCommand equals DefaultCommandFor(kind). Two tests drop an argument.

**Also touches:** src/Ghostman.Core/Ai/AiProviderFactory.cs:199, tests/Ghostman.Core.Tests/CliAgentProviderTests.cs:113, tests/Ghostman.Core.Tests/CliAgentProviderTests.cs:122

### 159. src/Ghostman.Desktop/Automation/UiAutomationDriver.cs, lines 67-71

**Done in:** `7d862e0`

**What:** GetState is Find with hidden controls included.

**Replace with:** UiAutomationDriver.Find: the /state route calls `driver.Find(q["id"], q["name"], q["type"], winIdx, includeHidden: true)`

**Checker's note:** Both return the first match over the same enumeration.

**What changes:** /state reports the control's real window number instead of 0 when no window is given.

**Also touches:** src/Ghostman.Desktop/Automation/UiDriverServer.cs:167

### 160. src/Ghostman.Desktop/Themes/Dark.axaml, line 18

**Done in:** `cd000a5`

**What:** InactiveSelectionBrush is defined in all six palettes and never used.

**Replace with:** nothing

**Checker's note:** Only the six definitions exist.

**Also touches:** src/Ghostman.Desktop/Themes/Light.axaml:19, src/Ghostman.Desktop/Themes/Midnight.axaml:19, src/Ghostman.Desktop/Themes/Mocha.axaml:19, src/Ghostman.Desktop/Themes/Paper.axaml:19, src/Ghostman.Desktop/Themes/Sakura.axaml:19

### 161. src/Ghostman.Core/Sharing/SyncEngine.cs, lines 94-107

**Done in:** `6dbfe8b`

**What:** Two 'if (!wipeDetected)' guards wrap loops over a list that was just emptied when a wipe is detected.

**Replace with:** Keep the PendingDeletes.Clear() and leave both foreach loops unguarded.

**Checker's note:** PendingDeletes.Clear() already empties both loops, so the anti-wipe guard stays.

**Also touches:** src/Ghostman.Core/Sharing/SyncEngine.cs:84

### 162. src/Ghostman.Core/Sharing/WorkspaceSync.cs, lines 250-255

**Done in:** `ced6249`

**What:** TakeTheirs handles globals in its own branch although ApplyRemoteItem already does exactly that.

**Replace with:** Delete the branch; globals fall through to ApplyRemoteItem(data, conflict.Remote, conflict.Local, mark: false).

**Checker's note:** ApplyRemoteItem and ApplySyncMetadata set the same revision and hash; with mark false nothing else is written. A globals conflict's Local is always GlobalsSyncItem over the same AppData, as that is the only globals ISyncItem and it is private.

**Also touches:** src/Ghostman.Core/Sharing/WorkspaceSync.cs:158

### 163. src/Ghostman.Core/Grpc/GrpcSchema.cs, lines 131-146

**Done in:** `8a5d896`

**What:** Ordering the descriptor files keeps a state dictionary just to detect import loops.

**Replace with:** A HashSet\<string\> and `if (!seen.Add(name)) return;`. FileDescriptor.BuildFromByteStrings refuses a missing dependency, and line 152 already turns that ArgumentException into a FormatException.

**Checker's note:** Run: BuildFromByteStrings throws ArgumentException for two-file loops and self-imports, which line 152 turns into a FormatException. Keep the existing 'does not include' check, which has the clearer message.

**What changes:** An import loop is reported as 'The schema is not valid: Dependency missing: ...'.

**Also touches:** src/Ghostman.Core/Grpc/GrpcSchema.cs:152

### 164. src/Ghostman.Server/SharedStore.cs, lines 781-788

**Done in:** `8273a6e`

**What:** Picking the next team owner runs two filtered sorts to get admins first, then the longest-standing member.

**Replace with:** Enumerable.MinBy: `var nextOwner = t.Members.Where(m => m != tMe).MinBy(m => (!string.Equals(m.Role, "admin", StringComparison.OrdinalIgnoreCase), m.JoinedAt));`

**Checker's note:** MinBy keeps the first on a tie and returns null for no members, as today; recounted about 6.

### 165. src/Ghostman.Server/SharedStore.cs, lines 364-368

**Done in:** `807e757`

**What:** EffectiveAccess only drops one element of EffectiveAccessWithIds' result, and its callers drop another.

**Replace with:** Callers use `var (role, _, _) = EffectiveAccessWithIds(col, user);`

**Checker's correction:** Line 356 also handles a missing collection, so there it must be s == null ? null : EffectiveAccessWithIds(s, user).EffectiveRole. The other two callers work as written.

**Also touches:** src/Ghostman.Server/SharedStore.cs:356, src/Ghostman.Server/SharedStore.cs:1170, src/Ghostman.Server/SharedStore.cs:1200

### 166. src/Ghostman.Server/ServerApp.cs, lines 302-303

**Done in:** `c3ed738`

**What:** Two response headers no client reads: X-Ghostman-Min-Version and X-Ghostman-Client-Outdated.

**Replace with:** nothing; X-Ghostman-Upgrade-Required and the message naming the minimum version stay

**Checker's note:** The client reads neither header (it looks for X-Ghostman-Min-Client-Version, a different name) and ADR 0051 asks only for the Upgrade-Required header.

**What changes:** The two headers disappear from 426 answers.

**Also touches:** src/Ghostman.Server/ServerApp.cs:194, tests/Ghostman.Core.Tests/SharingHttpTests.cs:439

### 167. src/Ghostman.Desktop/Views/RequestWorkspaceView.axaml.cs, lines 34-82

**Done in:** `630363a` (the key handlers were left in code)

**What:** Code-behind toggles a button's visibility and handles Enter/Esc keys that bindings cover, and the axaml repeats a few settings.

**Replace with:** `IsVisible="{Binding #PostResponseScriptTab.IsSelected}"` at RequestWorkspaceView.axaml:384, and KeyBindings on RequestNameBox and SearchBox as CookieTextBox has (axaml 860-863)

**Checker's correction:** Reject the KeyBindings part: only KeyboardDevice runs them, so Enter sent by the UI driver's /keys would stop working in the name and search boxes. Bind the button's visibility (unproven while the Scripts tab is not shown, which AiTestRunnerViewTests.cs:66 relies on), and keep ResponseTree's own IsVisible because ResponseViewerTests reads it; drop its parent's instead.

**Also touches:** src/Ghostman.Desktop/Views/RequestWorkspaceView.axaml:254,384,395,750

### 168. src/Ghostman.Desktop/Views/TreeDragDrop.cs, lines 130-136

**Done in:** `a322c97`

**What:** GetCollectionsViewModel handles a tree whose DataContext is a CollectionsViewModel, which the app never has.

**Replace with:** `static CollectionsViewModel? GetCollectionsViewModel(TreeView tree) => (tree.DataContext as MainViewModel)?.Collections;`

**Checker's note:** The one tree that enables drag and drop has MainViewModel as its DataContext, and no test refers to TreeDragDrop.

**Also touches:** src/Ghostman.Desktop/Views/SidebarView.axaml:213

### 169. src/Ghostman.Presentation/ViewModels/AiTestRunnerViewModel.cs, lines 339-344

**Done in:** `c246dbc`

**What:** RunTestsAsync repeats the body of the class's own ClearResults().

**Replace with:** ClearResults();

**Checker's note:** The status set by ClearResults() is overwritten in the same synchronous step.

**Also touches:** src/Ghostman.Presentation/ViewModels/AiTestRunnerViewModel.cs:242

### 170. src/Ghostman.Presentation/ViewModels/GeminiViewModel.cs, lines 299-386

**Done in:** `b5efac2`

**What:** The provider label is built three times, and TestConnectionAsync stops the stopwatch and resets TestSucceeded when it does not need to.

**Replace with:** string ProviderLabel =\> string.IsNullOrWhiteSpace(SelectedModel) ? ProviderDisplayName : \$"{ProviderDisplayName} ({SelectedModel})"; and delete lines 299, 305 and 306

**Checker's note:** The repeated label and stopwatch lines are redundant.

### 171. src/Ghostman.Presentation/ViewModels/CollectionRunnerViewModel.cs, lines 46-59

**Done in:** `bb5bad5`

**What:** Four one-line properties have no use in the app: RunnerStepViewModel.StepIndex and HasFailures, AiTestRunnerViewModel.TargetKind and DocumentationViewModel.IsFolder.

**Replace with:** nothing

**Checker's note:** No app use found.

**Also touches:** src/Ghostman.Presentation/ViewModels/AiTestRunnerViewModel.cs:142, src/Ghostman.Presentation/ViewModels/DocumentationViewModel.cs:74, tests/Ghostman.Presentation.Tests/DocumentationViewModelTests.cs:76

### 172. src/Ghostman.Core/Sharing/HttpSharingClient.cs, lines 73-190

**Done in:** `aa5b438`

**What:** The error path tests the kill-switch header twice and parses Retry-After by hand after .NET already did; GetPersonalWorkspaceAsync also re-implements Read\<T\>.

**Replace with:** Kill switch: header is true \|\| (status is 503 && msg contains "maintenance"). Drop lines 184-185, since RetryConditionHeaderValue.Delta already holds the seconds form. GetPersonalWorkspaceAsync() =\> await Read\<ScopeInfo\>(await Send(HttpMethod.Get, "v1/workspace/personal")). A static Flag(res, name) helper removes the repeated TryGetValues/Any expression.

**Checker's note:** Recounted 5 to 7 lines; the first kill-switch clause is contained in the third.

**What changes:** A malformed negative Retry-After is ignored.

**Also touches:** src/Ghostman.Core/Sharing/HttpSharingClient.cs:46, src/Ghostman.Core/Sharing/HttpSharingClient.cs:219

### 173. src/Ghostman.Core/Updates/UpdateChecker.cs, lines 124-128

**Done in:** `683bcdc`

**What:** The release's notes and publish date are parsed and stored but nothing reads them.

**Replace with:** nothing: ReleaseInfo(string Version, string ReleaseUrl), and lines 124-128 go.

**Checker's note:** Notes and PublishedAt are read nowhere, and all test constructions pass two arguments.

**Also touches:** src/Ghostman.Core/Updates/UpdateChecker.cs:7

### 174. src/Ghostman.Core/Sharing/HttpSharingClient.cs, lines 121-123

**Done in:** `242e4d2`

**What:** InviteTeamMemberAsync exists as two overloads where one only forwards a null role.

**Replace with:** One method, Task InviteTeamMemberAsync(string teamId, string email, string? role = null), on ISharingClient and here.

**Checker's note:** The only production caller passes a role, and two-argument test calls still compile. Both test fakes must change to the single three-parameter signature.

**Also touches:** src/Ghostman.Core/Sharing/ISharingClient.cs:126, tests/Ghostman.Desktop.Tests/TeamsDialogTests.cs:34, tests/Ghostman.Presentation.Tests/TeamsViewModelTests.cs:89

### 175. src/Ghostman.Core/Http/BodyFormatter.cs, lines 14-17

**Done in:** `f8bcf19`

**What:** The Reindent regex changes the indent width of finished JSON because .NET 8 could not set it.

**Replace with:** JsonSerializerOptions.IndentSize, passed through ReadableJson.Serialize.

**Checker's note:** Run for indents 0 to 10 on one nested sample with empty containers and escaped line breaks: identical output. Keep the clamp to 0-10, and build the options from the existing Indented ones so the relaxed encoder stays.

**Also touches:** src/Ghostman.Core/Http/BodyFormatter.cs:28, src/Ghostman.Core/Http/ReadableJson.cs:15

### 176. src/Ghostman.Server/ServerApp.cs, lines 44-53

**Done in:** `67c773a`

**What:** IsFeatureEnabledFor is five early returns for one boolean.

**Replace with:** `static bool IsFeatureEnabledFor(User user, bool on, HashSet<string> allow) => on \|\| allow.Contains("*") \|\| allow.Contains($"{User.NormIssuer(user.Issuer)}\|{user.Subject}") \|\| allow.Contains(user.Subject) \|\| (user.EmailVerified && allow.Contains(user.Email));`

**Checker's note:** The two dropped guards cannot change the result; recounted about 5.

### 177. src/Ghostman.Core/Ghostman.Core.csproj, lines 27-32

**Done in:** `fe7d08e`

**What:** Six vendored scripts are listed one by one as embedded resources.

**Replace with:** `<EmbeddedResource Include="Scripting\Vendor\.js" />`

**Checker's note:** The folder holds exactly those six .js files and a LICENSE, with no LogicalName or other metadata.

### 178. qa/tools/verify-real-window.ps1, lines 18-21

**Done in:** `644457a`

**What:** A branch that runs a seed script from one old, git-ignored QA report folder.

**Replace with:** Always use the inline seed that is now the else branch.

**Checker's note:** qa/reports is git-ignored with no tracked files, so only a machine with that old report takes the branch.

**What changes:** A machine that kept that report folder seeds the same small data as everyone else.

**Also touches:** qa/tools/verify-real-window.ps1:40

### 179. src/Ghostman.Presentation/ViewModels/EnvironmentsViewModel.cs, lines 158-162

**Done in:** `1522aaf`

**What:** AskAsync is a copy of CollectionsViewModel.AskAsync.

**Replace with:** Turn the CollectionsViewModel version into internal static Task\<string?\> AskNameAsync(Func\<string, Task\<string?\>\>? ask, string current), with a one-line instance wrapper there, and call CollectionsViewModel.AskNameAsync(AskRename, env.Name) here.

**Checker's note:** Identical helper.

**Also touches:** src/Ghostman.Presentation/ViewModels/CollectionsViewModel.cs:425

### 180. tests/Ghostman.Core.Tests/SharingHttpTests.cs, lines 761-764

**Done in:** `56289f3` (already removed with item 38)

**What:** A debugging leftover that throws when a log line contains the query canary.

**Replace with:** nothing; Assert.DoesNotContain(canaryQuery, log) at line 770 checks the same thing.

**Checker's note:** Assert.DoesNotContain(canaryQuery, log) later in the same loop checks the same condition. Do it before finding 106.

**What changes:** A failure no longer names the log category.

### 181. src/Ghostman.Presentation/ViewModels/GraphQLViewModel.cs, lines 102-124

**Done in:** `67119c7`

**What:** OperationNames is a hand-written observable property next to generated ones.

**Replace with:** \[ObservableProperty\] IReadOnlyList\<string\> operationNames = \[\]; and in Refresh `if (!names.SequenceEqual(OperationNames)) OperationNames = names;`, as line 133 does for ProblemLines

**Checker's note:** Keep the SequenceEqual guard.

**Also touches:** src/Ghostman.Presentation/ViewModels/GraphQLViewModel.cs:40

### 182. src/Ghostman.Core/Http/AuthSigner.cs, lines 73-77

**Done in:** `b22ad5b`

**What:** OAuth 1 builds its normalized parameters with the same expression as CanonicalAwsQuery.

**Replace with:** `var normalized = CanonicalAwsQuery(signParams);`, with the method given a neutral name such as CanonicalQuery.

**Checker's note:** The two expressions are identical.

**Also touches:** src/Ghostman.Core/Http/AuthSigner.cs:356

### 183. src/Ghostman.Core/GraphQL/GraphQLValidator.cs, lines 34-39

**Done in:** `10201f0`

**What:** A JsonDocument is parsed, its root cloned and the document disposed to get one element.

**Replace with:** JsonElement.Parse(text, options)

**Checker's note:** Run: same element, same LineNumber (null for a repeated name) and same messages. The two OidcSignIn lines get shorter but save no lines.

**Also touches:** src/Ghostman.Core/Sharing/OidcSignIn.cs:174, src/Ghostman.Core/Sharing/OidcSignIn.cs:208

### 184. src/Ghostman.Server/StoreRules.cs, lines 82-92

**Done in:** `68583cb`

**What:** DeserializeItem repeats the kind and empty-body test five times.

**Replace with:** `T? As<T>(string k, JsonSerializerOptions? o = null) where T : class => kind == k && !string.IsNullOrEmpty(body) ? JsonSerializer.Deserialize<T>(body, o) : null; return new(id, revision, As<RequestDef>("request"), As<Folder>("folder"), updatedBy, As<CollectionDef>("collection", JsonOptions), As<EnvironmentDef>("environment", JsonOptions), As<GlobalsDef>("globals", JsonOptions));`

**Checker's correction:** The local function needs a block body, so the saving is about 4, not 6. Keep passing JsonOptions only for the last three kinds.

### 185. src/Ghostman.Desktop/Views/SettingsView.axaml.cs, lines 29-37

**Done in:** `b36d6d3`

**What:** WirePaneLayout syncs the pane layout picker by hand.

**Replace with:** A `SelectedIndex` binding on the picker to a small MainViewModel index property or converter

**Checker's correction:** A two-way index needs a new view-model property and one more change notification, about 6 lines, so about 4 are saved. It must ignore an index of -1.

**What changes:** The picker follows Alt+L while Settings is open; today it does not.

**Also touches:** src/Ghostman.Desktop/Views/SettingsView.axaml.cs:13

### 186. src/Ghostman.Presentation/ViewModels/SharingViewModel.cs, lines 43-44

**Done in:** `27d138b`

**What:** The three-argument constructor only forwards nulls to the five-argument one.

**Replace with:** Give the main constructor AppData? data = null and delete the overload.

**Checker's note:** Optional parameters do not become ambiguous, because the other constructor takes AppData first.

**Also touches:** src/Ghostman.Presentation/ViewModels/SharingViewModel.cs:46

### 187. src/Ghostman.Presentation/ViewModels/SharingMembershipViewModel.cs, lines 25-232

**Done in:** `01a9320`

**What:** The Disconnect() =\> Detach() wrapper and the moving field behind IsMoving add nothing.

**Replace with:** DisconnectCommand = new(() =\> Detach(), () =\> HasLostAccess); public bool IsMoving { get; private set; }

**Checker's note:** Detach() takes no arguments, so DisconnectCommand can call it directly. moving is used only by IsMoving and SignInHereAsync.

### 188. src/Ghostman.Core/Scripting/ScriptContextBridge.cs, line 30

**Done in:** `64053b9`

**What:** \_totalRequests always has the same value as \_nextRequestId.

**Replace with:** if (\_nextRequestId \>= ScriptRunner.MaxSendRequests) return -2;

**Checker's note:** Both counters start at 0 and change only together.

**Also touches:** src/Ghostman.Core/Scripting/ScriptContextBridge.cs:176, src/Ghostman.Core/Scripting/ScriptContextBridge.cs:179

### 189. src/Ghostman.Presentation/ViewModels/SharingViewModel.cs, lines 95-96

**Done in:** `a6f6b0a`

**What:** The public Data and Store properties are read by nobody.

**Replace with:** nothing; the class uses its data and store fields

**Checker's note:** No reader of Sharing.Data or Sharing.Store in src or tests.

### 190. src/Ghostman.Presentation/ViewModels/UpdatesViewModel.cs, lines 15-57

**Done in:** `9950796`

**What:** The openUrl constructor argument and CheckOnStartupAsync's token are never passed, and the OperationCanceledException catch sits above a bare catch that also swallows it.

**Replace with:** Drop the two parameters, line 19 and line 57; the OpenUrl property stays.

**Checker's correction:** The evidence is wrong for openUrl: UpdateCheckTests:94 passes it and must set the OpenUrl property instead. The OperationCanceledException catch is at line 61, not 57, and CheckAsync(ct) becomes CheckAsync().

**Also touches:** src/Ghostman.Desktop/Views/MainWindow.axaml.cs:59, src/Ghostman.Desktop/Views/MainWindow.axaml.cs:72

### 191. src/Ghostman.Presentation/ViewModels/MainViewModel.cs, lines 298-299

**Done in:** `57fd122`

**What:** SettingsCommand raises an event whose only subscriber calls straight back into the same view model.

**Replace with:** SettingsCommand = new(() =\> Tabs.OpenSettings()); delete the SettingsRequested event and its subscription

**Checker's note:** The only subscriber calls Tabs.OpenSettings().

**Also touches:** src/Ghostman.Presentation/ViewModels/MainViewModel.cs:92, src/Ghostman.Desktop/Views/MainWindow.axaml.cs:44

### 192. src/Ghostman.Desktop/Views/SidebarView.axaml.cs, lines 269-381

**Done in:** `9b82960`

**What:** NodeContextMenu has an unused `gesture` parameter, a redundant Clear and about 24 lambdas that all select the node and run a command.

**Replace with:** `Item(icon, header, command, parameter = null)` that sets `vm.Collections.Selected = node` and then executes the command

**Checker's correction:** The unused gesture parameter and the Clear call are 2 lines. Changing the lambdas to a command argument shortens lines but removes none.
