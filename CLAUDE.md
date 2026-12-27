# KitchenCore

Family app for the week menu (part 1), shopping list (part 2) and other family
tasks later. Data is YAML files on disk, no database.

The full implementation plan lives in `.local/plan.md` -- untracked and local to
this machine, so the canonical data format is restated below rather than only
living there.

## Data format

Identity is the (date, slot) pair. No ids.

```yaml
# data/menu/2026/2026-09.yaml -- one file per month. Year files from before
# (2026.yaml, hand-split 2026-1.yaml) are still read, and split into months at
# startup unless that could lose something (then left, with a warning logged).
year: 2026
days:
  2026-09-23:
    lunch:
      title: Steak / pâtes / pesto
      notes: |
        Sortir la viande le matin.
      links:
        - https://example.com/pesto
      articles:                  # what to order for it; omitted when empty
        - title: Pavés de saumon d'Ecosse x2 250g
          url: https://auchan.lu/saumon-truite/17068-...html
          quantity: "1"          # free text, always written quoted
        - title: Riesling 75 cl
          list: delhaize         # a shopping.lists key; absent = the weekly list
        - Citron                 # a bare line is a title alone (url/quantity/list optional)
    dinner:
      title: Tartiflette
```

Articles belong to the dish: they move and copy with it, survive every other
operation (shift, default eaters, month split), and are set through the ordinary
`PUT /api/menu/entry` (the entry body carries `articles`, each with an optional
`list`). An article's `list` is the shopping list it is bought on: a key of config
`shopping.lists`, matched without case and stored as config spells it; absent, null
or the weekly list's key all mean the weekly list, and are stored as nothing. PUT
refuses (400) a key config does not have. A hand-edited unknown key is read, kept
in the file as written, treated as the weekly list, and reported as a DataIssue
by `MenuStore.LoadRange` (`MenuArticleLists` holds the rule, shared with the client).

Each list tab shows, behind its "Menu articles" pill (on or off per device), the
meals with articles **for that list**, each with only those articles: the weekly
list for the meals its trip covers (`CoversFrom..CoversTo`), through
`GET /api/shopping/sessions/{week}/menu-articles`; an ad hoc list, which has no
dates, for the meals from today over `ShoppingListMenuArticles.WindowDays` (14)
days, through `GET /api/shopping/lists/{list}/menu-articles`. Both answer with
each article's `list` resolved. A meal whose articles span two lists shows on
both tabs. The group's tick is the meal's own `inCart`, set through
`.../menu-articles/in-cart` under either route. Nothing is copied onto the list.

A slot holding more than one entry is written as a sequence and flagged in the
UI. The reader also tolerates a literally repeated key, which is what a person
hand-editing the file would produce:

```yaml
  2026-09-23:
    dinner:
      - title: Tartiflette
      - title: Chili
```

Undated "any day" requests live in `data/menu/requests.yaml` as a plain
sequence, addressed by ordinal and guarded by title.

Dish votes live in `data/menu/votes.yaml`, a plain sequence created by the first
vote:

```yaml
votes:
  - dish: Saumon poêlé, brocoli vapeur, quinoa   # the title as voted
    stars: 4                                     # 1-5
    by: G            # a configured person; absent = anonymous
    meal: 2026-12-30 # the dated meal it was given from, optional
    slot: lunch      # optional
    at: 2026-12-30   # the day only, never a time (a time helps de-anonymise)
```

Ratings group by `DishTitles.Key` (= `ShoppingTitles.Key`), so a dish served on
several dates shares one rating. Any approved device votes, viewers included, as
often as it likes. A **named** vote replaces that person's earlier vote(s) for the
same dish key, whatever the date: the new vote takes the first one's place in the
file (new stars, spelling, meal, slot, day) and any further ones left by
hand-editing are removed; a vote that never counted (seven stars) is not matched
and stays. Reading counts what the file holds and never rewrites it. **Anonymous**
votes are always appended -- anonymity matters more than a tamper-proof count. The
star control shows the chosen person's current rating, so a tap visibly changes it;
with nothing remembered on the device it defaults to the device's person.

Removing votes. `DELETE /api/menu/votes?title=...&by=G` removes that person's
counted vote(s) for the dish key (what a new named vote would replace); allowed
only to a device whose person is G, or to an admin (403 otherwise, 404 when there
is nothing to remove). Anonymous votes have no ids, so an admin addresses one like a
request: `GET /api/menu/votes/anonymous?title=...` lists `[{ordinal, stars, at,
meal, slot}]` (ordinal = 0-based place in votes.yaml), and
`DELETE /api/menu/votes/anonymous/{ordinal}?title=...&stars=4&at=2026-12-20`
removes it only if the vote there is still anonymous with that dish key, stars and
day (else 404, nothing removed). Both are `RequireAdmin`. All three answer with the
dish's new rating (all zeros once no vote is left), commit through
`NotifyAnonymous()`, and use the device only for the permission check.
**The device is never recorded**: not in the file, not in a log
line, not in git -- `GitSyncService` commits `menu/votes.yaml` on its own first
(`git commit -- menu/votes.yaml`, author "KitchenCore votes", via
`NotifyAnonymous()`), and excludes it from the `git add` of the device-named
commit, so a vote can never be squashed into a commit carrying a name. A vote
that makes no sense when hand-edited is a DataIssue, left out of the ratings, and
kept on the next write; a file that does not parse is never written over.

A device can carry a **person** (`person:` in config/devices.yaml, through
`DeviceRecord`/`DeviceUpdate`, exposed as `Identity.Person` on `/api/auth/me` and
`DeviceSummary.Person` in the Admin list): a configured person's key, `anonymous`
(`DevicePersons.Anonymous`, a shared device), or absent = not said yet. The admin
sets or clears it (`PATCH /api/admin/devices/{id}` with `person`: a key,
`anonymous`, or `""` to clear; anything else is 400). A device may set its own
**once**, while it has none: `PUT /api/auth/me/person {"person":"G"}` (409 once
set) -- so a child cannot switch their phone to a sibling and remove the sibling's
votes. A stored key config no longer has reads as not set. Single-user mode
reports `anonymous`.

Shopping is one session per week, keyed by the week's first day, one file per
month of the week's first day (`data/shopping/2026/2026-10.yaml`); an old year file
is split the same way. Items are addressed like requests: ordinal
plus title guard.

```yaml
year: 2026
weeks:
  2026-10-12:
    order: 2026-10-13 20:00      # both optional: a week without dates takes the
    delivery: 2026-10-15 15:00   # nearest earlier edited week's, shifted by whole
    placed: true                 # weeks, else config `shopping:` (Tue 20:00/Thu 15:00)
    items:
      - title: Lait
        by: Emma                 # requestors may remove only their own
        status: bought           # or notFound / refused; absent = still to get.
                                 # Placing the order makes open items bought.
        photo: 2026-10-12/3f2a….jpg   # under data/shopping/photos/, one folder per
                                      # week; reused items share the file
```

That is the **weekly** list (Auchan). The other lists are ad hoc -- no dates, one
running list each in `data/shopping/lists/<key>.yaml` (`items:` as above), with
pictures in `photos/<key>/`. Lists are config (`shopping.lists` in app.yaml: key,
labels, `weekly: true` on at most one), one tab each at `/shopping/<key>`; without
it the default is auchan (weekly), delhaize, others. Items move between lists
(`items/transfer`); never between two weeks -- that is postpone.

Photos are served by `/api/shopping/photos/...` behind the device header, so the
page loads them through `js/photos.js` (fetch + blob URL), not `<img src>`. The
type is sniffed from the bytes on upload, never taken from the request. A file
is deleted only when no item in any year still points at it.

Shopping titles compare loosely (`ShoppingTitles.Key`: case, accents, spacing,
a plural s/x): adding something already on the list reopens it instead of
adding a second line, and suggestions list each thing once.

## Running it

```
./scripts/dev.ps1 <scenario>        # stop any server, build, run
./scripts/reset-fixtures.ps1        # put fixtures/ back
./scripts/init-git-fixture.ps1      # build the 'git' scenario's repo + remote
```

Every scenario under `fixtures/` has a launch profile that points the app at it:

```
cd src/KitchenCore.Server
dotnet run --launch-profile basic      # or empty, sharded, duplicates, git, ...
```

Profiles set `KITCHENCORE_DATA_PATH` / `KITCHENCORE_CONFIG_PATH`; the defaults
are the container paths `/app/data` and `/app/config`. Adding a scenario is a
folder plus a profile entry, no code.

Fixture folders are written to on purpose -- `git diff fixtures/` shows exactly
what the app wrote. Reset with `./scripts/reset-fixtures.ps1`, **not** plain
`git checkout`: the app creates files that were never committed (config/devices.yaml
as soon as a device asks for access, requests.yaml as soon as someone asks for a
meal), and a checkout leaves those behind, where they turn up in the next test
run as inexplicable failures. The script does checkout *and* clean.

Tests copy a scenario to a temp directory, so `dotnet test` never dirties the
working tree -- and they identify their own data rather than assuming a scenario
is pristine, for the same reason.

## Architecture decisions

These are settled; don't relitigate them without a reason.

- **Entry identity is the (date, slot) pair.** No id field anywhere, so the YAML
  stays hand-editable. One consequence: a day can hold the same slot twice. That
  is tolerated in the file and flagged as an error in the UI, never merged.
- **Slots are config, not data.** `config/app.yaml` defines them; the family can
  add "brunch" without touching a year file.
- **Drop on an occupied slot always asks**: insert / shift-right / overwrite.
  There is no silent overwrite and no swap. Scheduling a request asks too.
  Ctrl/Cmd while dragging copies instead of moving.
- **Menu views open in reading mode**, even for editors; edit mode (`EditMode`,
  in-memory, shared across the menu views) turns on add targets, dragging and
  the editor. The three views share their plumbing through `MenuViewBase`.
- **Slots are aligned rows.** The week is ONE CSS grid (days = columns, slots =
  rows), not seven per-day stacks -- those misalign the moment a day skips a slot
  or holds two. Every day renders every slot; empty cells are the "add here" target.
  On a phone (no cross-day alignment to keep) the same cells render as a list of
  day cards instead; `MenuGrid` draws both through one `CellBody`, CSS shows one.
- **Git is detected, not configured.** Enabled iff `.git` sits *directly* at the
  data root. Deliberately does not walk up to an ancestor repo: otherwise pointing
  a launch profile at `fixtures/basic/data` would find KitchenCore's own source
  repo and commit menu edits into the codebase. Remote and branch come from the
  repo; config supplies only the token and committer identity.
- **`/app/config` is mounted separately** from `/app/data` and is never git-synced:
  it holds the GitHub token and the device list.

## Desktop app

`src/KitchenCore.Desktop` is a Photino window pointing at a KitchenCore server.
Photino wraps the OS's own webview (WebView2 / WebKitGTK / WKWebView) rather than
bundling a browser, so the build is a few MB rather than a few hundred -- the app
is already a web app, so the desktop build is genuinely just a window at a URL.

The trade: it is **not self-contained on Linux**, which needs `libwebkit2gtk`
installed. Windows and macOS ship their webview with the OS.

**Standalone mode hosts the real server in-process** (`EmbeddedServer` calls the
same `KitchenCoreHost.Build` the server executable does), bound to loopback, so
the app works with nothing else set up. Two things make that work and are easy to
undo by accident:

- `builder.WebHost.UseStaticWebAssets()` -- ASP.NET only loads the static assets
  manifest by itself in Development. This process is Production, so without it
  every asset returns 200 with **zero bytes** and the window is blank.
- The desktop csproj uses `Microsoft.NET.Sdk.Web`. A plain console project never
  runs the targets that produce the assets manifest at all.

Single-user mode (`KITCHENCORE_SINGLE_USER`) reports a standing admin so nobody
has to approve a device with themselves. It is gated on the flag **and** the
request coming from loopback -- the flag alone would turn a stray environment
variable on a real server into open admin access.

**`[STAThread]` on Main is load-bearing.** WebView2 requires a single-threaded
apartment. Top-level statements run as MTA, which leaves the WebView created but
never initialised: the window opens and paints *nothing* -- for any content,
including a trivial raw HTML string -- with no error logged anywhere. There is
nothing to find by investigating the content, the URL or the server. The same
comment sits in MarkdownBlaze's Program.cs; check sibling projects before
bisecting package versions.

The package is **PhotinoX** (a maintained fork), matching MarkdownBlaze, not
`Photino.NET`. Its API differs: `LoadString` not `LoadRawString`,
`RegisterSizeChangedHandler`/`RegisterClosingHandler` not the `...Handler` events,
and `new PhotinoApplication().Run(window)` rather than `window.WaitForClose()`.

First run asks for the server address and a name for the device, and writes
`config.yaml` under the platform's app-data folder
(`%APPDATA%wetsKitchenCore` on Windows, `~/.config/bwets/KitchenCore` on
Linux). Photino offers no native dialogs by design, so that prompt is an HTML
page rendered in the same webview, talking back over `window.external.sendMessage`.
The device name is passed to `/access?device=...` so the web app prefills it.

## Android app

`src/KitchenCore.Android` is a .NET Android WebView onto a KitchenCore server --
the phone counterpart of the desktop's server mode, with no standalone mode.
First run asks for the server address and a device name (an HTML page from
`LocalPages`, answering through `kitchencore://` links the activity intercepts),
checks `/healthz`, then opens `/access?device=...`: the normal device approval,
with the token in the WebView's localStorage like any browser.

It is **not in KitchenCore.slnx**: it needs the `android` workload and an SDK,
which nobody should need to run the server or the tests. CI builds it in its own
job and keeps the APK as an artifact; the release attaches a signed one. A stable
signing key comes from the `ANDROID_KEYSTORE*` secrets -- without them each
release is signed with a different debug key and will not install over the last.
The key's only copy outside GitHub is in `~/.kitchencore/` on the maintainer's
machine; GitHub secrets cannot be read back, so lose both and every phone has to
uninstall (and re-request access) once.

Obtainium installs it straight from the GitHub releases, which works because:
one `.apk` per release, the tag `v1.0.N` matches the APK's version name `1.0.N`,
releases are not marked prerelease, and the signature never changes. Keep all
four true. The version code is the release run number, so it only grows.

What a bare WebView does not do and `MainActivity` adds: `<input type=file>`
(capture goes straight to the camera app through a FileProvider -- deliberately
no CAMERA permission, which would then have to be granted first), back walking
the page history (OnBackInvokedDispatcher; Android 16 no longer calls
OnBackPressed), padding for the bars and keyboard under Android 15's enforced
edge-to-edge, and other sites opening in the browser. The root namespace is
`KitchenCore.Droid` because inside `KitchenCore.Android`, `Android.App` resolves
to the wrong thing.

## Icons

One mark everywhere: the header's `BrandMark.razor`. `resources/icon.svg`,
`resources/icon-maskable.svg` and `wwwroot/favicon.svg` carry it, and
`scripts/render-icons.ps1` renders every PNG and the `.ico` from them (headless
Chrome). Android's adaptive icon is a vector drawable of the same paths. Change
the SVGs and re-run the script; the outputs are committed.

## URLs

```
/                  -> redirects to /menu/week
/menu/week         the main view
/menu/multi-week   drag-and-drop across several weeks
/menu/list         tree/list grouped by month and week
/menu/votes        rate the lunches, as the device's person
/shopping          part 2
```

Section first, then view. API routes mirror it: `/api/menu/...`, `/api/shopping/...`.

`/menu/votes` is not a `MenuViewBase` view: it lists the lunch dishes from
`GET /api/menu/votes/lunch-dishes` (`LunchDishesView`: slot `lunch`, served up to
today over the last 365 days, plus older lunches with votes and dishes voted from
a lunch; eating-out meals and `DishTitles.IsPlaceholder` titles -- Restes,
Tartines, WOLT, "?" -- left out; one row per dish key with timesServed,
lastServed, average, count, byPerson, anonymous). Who votes comes from the device:

- **person set** (G): no selector; each row shows G's own stars (a tap votes
  through `POST /api/menu/votes`, so it replaces) and, when rated, an x to remove
  the rating after an inline confirm.
- **anonymous**: a G / A / O / C / Anonyme bar, Anonyme selected on every load
  (never remembered, so the next person does not vote as the last). Anonyme votes
  are appended; a named pick votes like a named vote. With Anonyme there is no own
  rating: the stars show what was just given, totals always show, no filter, and
  the sort ranks by the overall average. A shared device cannot remove a named
  vote (the server rule), unless it is an admin.
- **not set**: a one-time "who uses this device?" card (G, A, O, C, Anonyme) that
  calls `PUT /api/auth/me/person`.

Voting is meant to be fun. Both star controls (the meal dialog's `DishVote` and
the page rows) draw `StarIcon` (an SVG: empty = outline in `--outline`, chosen =
filled saffron), pop the chosen stars, and answer a vote with a line for the stars
given, with a face (😍 😋 🙂 😕 🙈); a dish not voted on shows a prompt instead
("Le chef attend ton verdict…"), picked once per dish so it does not flicker.
Animations stop under `prefers-reduced-motion`. The lines are **not** in the resx
files: `KitchenCore.Shared/VoteCheers.Messages.cs` holds one table per language
(pools 1-5 and `Prompt`, 20+ each), `VoteCheers.Pick` draws one, never the last
one shown, and falls back to English for a language without a table. Extend a
pool by adding lines; a language is a new table. `VoteCheerService` (client)
remembers the last line per device (`kitchencore.votes.lastCheer`). Tone, as the
family asked: the cooking may be roasted, with mild swearing (merde, bordel; damn,
crap), but only ever about the food -- nothing about a person.

A "Show totals" switch adds average, count, each person's rating and the anonymous
count; on an admin device the anonymous count opens the dish's anonymous votes
(stars, day) with a two-tap delete each. Filter (All / Rated / Not rated, against
the voter's own votes), sort (descending / ascending) and the totals switch are
remembered per device (localStorage `kitchencore.votes.*`). `LunchDishOrder.For`
holds the rule: by the voter's rating, ties by overall average then times served
in the same direction, then title; dishes the voter has not rated come **after**
the rated ones in both directions, best average and most served first. The order
is set on load and on any control or voter change, never after a tap (a row does
not jump away under a finger); a Re-sort button appears instead.

## Shopping (part 2, already shaping part 1)

A shopping trip has **two** moments, each with a date *and* a time:

- **order** -- when the order must be placed
- **delivery** -- when it arrives, or when the store trip happens

Both are **predicted** until the order is actually placed, at which point they
become confirmed. The UI has to show which of the two it is: a predicted date
is a plan, a confirmed one is a commitment.

Both appear on the menu calendar as a pill in the slot their time of day falls in
("20:00 Order by" against dinner): **blue for the order deadline, green for the
delivery.** They are markers on the week and multi-week grids, not menu entries,
so they sit above the slot's meal rather than occupying it. (Implemented with the week grid in S3/S4;
the model exists now so the home card and the grid agree.)

## Frontend conventions

- Blazor **WebAssembly** + minimal API. Server owns the files; client talks JSON.
- **Fluent UI Blazor v5** (prerelease) for components, **Material You** for colour.
  Do not add `Microsoft.FluentUI.AspNetCore.Components.Icons`: the 5.x package
  still depends on Components 4.14.4. Use small inline SVGs instead (see
  `Components/BrandMark.razor`).
- **Themes are data.** A theme is a map of tokens in `Styles/themes/`. Adding one
  (Nord and Darcula are there already) is: a map file, a line in the `$themes`
  registry in `_themes.scss`, a row in `ThemeCatalog.cs`. `emit-theme` asserts the
  token set is complete at build time, and bridges Fluent's own design tokens to
  ours -- Fluent injects its stylesheet after ours at runtime, so overriding its
  rules does not work; repointing its tokens does.
- **Auto theme writes no `data-theme` attribute**, leaving `prefers-color-scheme`
  in charge. `index.html` applies the stored theme before Blazor boots to avoid a
  flash of the wrong one.
- **Language and theme are per-device** (localStorage), not per-user.
- Slot colours come from the active theme via `SlotTone.cs`, which maps a slot key
  to one of six tones -- stable across restarts, since slots are user-defined.

## Gotchas hit already

- **Static web assets are asked for explicitly** in `KitchenCoreHost.Build`
  (`UseStaticWebAssets()`). ASP.NET only loads that manifest by itself in the
  Development environment, and the failure everywhere else is vicious: the app
  starts, `/healthz` answers happily, and every asset returns **200 with zero
  bytes**, so the page is blank with nothing in any log. It cost three separate
  debugging sessions -- the container, the desktop app, and a plain
  `dotnet run --no-launch-profile` -- before being fixed in one place. Do not
  remove it, and do not assume a blank page means the content is wrong.

- **Fluent v5 injects an adopted stylesheet** containing
  `body { height: 100dvh; overflow: hidden }` -- it assumes an app-shell where an
  inner region scrolls. Adopted sheets are author-level and applied after ours,
  so they win every tie. Beat them with an extra element in the selector
  (`html body`), not `!important`. The same ordering is why Fluent's design
  tokens are repointed at ours rather than its rules being overridden.
- **Drag and drop lives in `wwwroot/js/drag.js`, not in Blazor.** Handling
  pointermove in C# meant an interop call plus a re-render per move and was
  visibly laggy. JS owns the gesture and calls .NET once, on drop. Three things
  there are load-bearing: `setPointerCapture` (without it a drag cannot leave its
  own column), swallowing the `click` that follows a drag (otherwise every drop
  opens the edit dialog), and returning early when the drop cell is the source
  cell (otherwise an imprecise drag asks what to do).

- `.NET 10` serves the WASM client through `app.MapStaticAssets()`. The legacy
  `UseBlazorFrameworkFiles()` + `UseStaticFiles()` pair does not serve `_framework`.
- Singletons in the client must not depend on a scoped `HttpClient`; the client's
  `HttpClient` is registered as a singleton.
- Switching culture at startup needs
  `<BlazorWebAssemblyLoadAllGlobalizationData>true</BlazorWebAssemblyLoadAllGlobalizationData>`.
