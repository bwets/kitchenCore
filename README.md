# KitchenCore

The family week menu, and later the shopping list.

Plan the week's meals on a calendar the whole family can open — the tablet in the
kitchen, a phone in the supermarket, a laptop. No database: the menu is a folder
of YAML files you can read, hand-edit, and keep in git.

![the week view](resources/icon_512.png)

## Why it works this way

**The menu is files, not rows.** A month is one file, `menu/2026/2026-12.yaml`,
small enough to read at a glance. You can read it, edit it in any text editor,
diff it, and restore last March from git history. The app never becomes the only
thing that can open your data.

**Meals are identified by where they sit** — the (date, slot) pair — so there are
no ids cluttering the file. One consequence is deliberate: a day *can* end up
with two dinners, and rather than silently merging them the app flags it and lets
you resolve it.

**Nothing is decided silently.** Dropping a meal onto an occupied slot always
asks: keep both, shift the rest along, or replace. Shifting shows you exactly
which other meals it would push before you agree.

**Git sync is detected, not configured.** If the data folder is a git repo, the
app commits and pushes, attributing each commit to whoever made the change. If it
isn't, nothing syncs and the header says so.

## Running it

### Server, with Docker

```bash
docker run -d --name kitchencore -p 8080:8080 \
  -v /srv/kitchencore/data:/app/data \
  -v /srv/kitchencore/config:/app/config \
  ghcr.io/bwets/kitchencore:latest
```

Two mounts, and the distinction matters: `/app/data` holds the menu and is the
folder you sync to git; `/app/config` holds the GitHub token and the list of
approved devices, and is deliberately **outside** it.

Or with `docker-compose.yml` from this repo:

```bash
docker compose up -d
```

### Desktop

Download the latest [release](https://github.com/bwets/kitchenCore/releases):

- **`.msix`** — installs properly, with a Start menu entry. It is self-signed, so
  import the accompanying `.cer` into *Local Machine → Trusted People* first.
- **`.zip`** — portable, no install.

On first run it asks where the menu should live:

- **On this computer** — the server runs inside the app and the menu is a folder
  on that machine. Nothing else to set up.
- **On a server** — a window onto a KitchenCore the family already runs.

Either way it asks for your name, because a standalone menu folder is often a git
clone shared with the family server, and those commits need attributing.

Settings live in `config.yaml` under `%APPDATA%\bwets\KitchenCore` (or
`~/.config/bwets/KitchenCore`).

### Android

The app is a window onto a KitchenCore server: it asks for the server's address
and a name for the phone, then asks for access like any new device.

**With [Obtainium](https://obtainium.imranr.dev)** (recommended — it installs
updates as they are released):
[add KitchenCore to Obtainium](https://apps.obtainium.imranr.dev/redirect?r=obtainium://add/https://github.com/bwets/kitchenCore),
or in Obtainium choose *Add app* and paste `https://github.com/bwets/kitchenCore`.

**By hand:** download `KitchenCore-<version>-android.apk` from the latest
[release](https://github.com/bwets/kitchenCore/releases) on the phone and open
it, allowing installs from that source when asked.

Every release is signed with the same key, so an update installs over the app
and keeps its access. Android 7 or later.

## Access

There are no accounts and no passwords. A device asks for access with a name, an
admin approves it, and each device gets a role per section:

| Role | Can |
| --- | --- |
| **Viewer** | Read the menu |
| **Requestor** | Ask for a meal, on a day or on no particular day |
| **Editor** | Everything |

The first admin exists via a one-time `adminBootstrapCode` in `config/app.yaml`.
Only the SHA-256 of a device token is ever stored.

A device can also be tied to a **person** (one of the family's initials), or to
**Anonymous** for a shared device such as the kitchen tablet. The admin sets it in
the Admin page; a device with none is asked once, on the Votes page, and after that
only an admin can change it.

## The data format

```yaml
# data/menu/2026/2026-09.yaml
year: 2026
days:
  2026-09-23:
    lunch:
      title: Steak / pâtes / pesto
      notes: |
        Sortir la viande le matin.
      links:
        - https://example.com/pesto
    dinner:
      title: Tartiflette
```

Meal slots are defined in `config/app.yaml`, not in the data, so adding "brunch"
never means touching a year file. Notes are Markdown. Undated requests live in
`data/menu/requests.yaml`.

A meal can carry `articles:`, the exact shop products to order for it (title,
link, quantity, and the shopping list it is bought on, `list:`, the weekly one
when left out); each list's tab can show its own: the weekly list for the meals
its trip covers, the other lists for the meals of the next 14 days. Dishes get 1 to 5 stars from anyone, in `data/menu/votes.yaml`, under a
family member's initial or anonymously: the device that voted is never recorded,
and votes are committed to git under a neutral name, never a device's. A vote under
a name replaces that person's earlier rating of the dish; anonymous votes add up.
The **Votes** page (`/menu/votes`) lists the lunches served over the last year (and
older ones already rated), without leftovers, sandwiches or meals out, each with
how often and when it was last served. It votes as the device's person and shows
their own stars; they can take a rating back. A switch adds the totals (average,
count, each person's rating), a filter shows all, rated or not-rated dishes, and a
sort puts their best or their worst first (dishes they have not rated always come
last). A shared (Anonymous) device keeps a G / A / O / C / Anonymous bar, Anonymous
by default. An admin can also see and remove a dish's anonymous votes one by one.

The reader is deliberately more forgiving than the writer: it copes with a
repeated slot key, a stray date format, or a file somebody made a mess of, and
reports the problem in the UI rather than refusing to start. The writer only ever
emits valid, deterministically ordered YAML, so a git diff shows what actually
changed.

## Development

```bash
dotnet run --project src/KitchenCore.Server --launch-profile basic
```

`fixtures/` holds ten scenarios — an empty first run, a sharded year, a week
spanning New Year, deliberately broken files, a git-backed folder — each with its
own launch profile. Adding one is a folder and a profile entry.

```
./scripts/dev.ps1 <scenario>        # stop any server, build, run
./scripts/reset-fixtures.ps1        # put fixtures/ back after a dev run
./scripts/init-git-fixture.ps1      # build the git scenario's repo and remote
./scripts/render-icons.ps1          # render every icon from resources/*.svg
node scripts/import-notion.mjs <export> <out> <year>   # one-off Notion import
```

Dev runs write into the scenario they are pointed at, on purpose:
`git diff fixtures/` shows exactly what the app wrote. Use the reset script
rather than `git checkout`, because the app also creates files that were never
committed.

```bash
dotnet test
```

`CLAUDE.md` records the architecture decisions and the traps already hit — worth
reading before changing the storage layer or the desktop build.

## Built with

.NET 10, Blazor WebAssembly over a minimal API, Fluent UI components on a
Material You palette, [PhotinoX](https://github.com/tryphotino) for the desktop
window, YamlDotNet, Markdig. The wordmark is set in
[Fraunces](https://github.com/undercasetype/Fraunces) (OFL), bundled rather than
linked so it still renders with the Wi-Fi down.

## Licence

MIT. See [LICENSE](LICENSE).
