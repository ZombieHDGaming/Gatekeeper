# Gatekeeper

Desk tool for Start.GG tournaments: imports every participant with their events and what they owe, lets staff
record payments and check-ins, and re-syncs from Start.GG every 30 seconds without touching local changes.

A native desktop app (Avalonia, .NET 10) that also serves the same UI to browsers on the network at
`http://<this-machine>:5080`.

## Run

```sh
dotnet run --project src/Gatekeeper              # desktop window + web UI
dotnet run --project src/Gatekeeper -- --headless  # web UI only
dotnet test
```

The first launch asks for an admin name and a 6 to 8 digit PIN. After that, signing in is just
entering your PIN, which identifies you, so every PIN is unique; five wrong PINs in a row lock sign-in from that
device for a minute. Then:

1. Under **Settings**, press **Sign in to Start.GG** and log in as a tournament admin in the window that opens. Balances and per-event
   paid flags only exist on Start.GG's internal site API and are admin-only; Gatekeeper reads the session from that
   window once Start.GG confirms it is signed in, then closes it. When the session expires the status line says
   balances have stopped coming through: sign in again. The window uses the system web view (WebView2 on Windows,
   WKWebView on macOS, WebKitGTK 4.1 on Linux).

   Optionally also save a **developer API token** (Start.GG > Developer Settings); names, events and check-in then
   come from the public API. With neither, players, events and entry fees still import, but amounts owed don't.
2. Paste a tournament link, slug or short link (`Start.GG/xyz`) in the header and **Import**. One tournament is tracked at a time;
   importing another moves the current one to the **Archive**.

Admins can also add staff accounts in Settings, set how long a UI may sit idle before it returns to the sign-in screen
(60 seconds by default), and turn on asking for the PIN again after every change. Staff can record payments, check-ins and notes; only admins import,
void payments, and manage users and credentials.

## Local changes win

Start.GG's balance and check-in are stored separately from local values, and a sync only writes the former.

- Recording a payment, or overriding the amount owed or check-in, sets a local value that is shown from then on.
- If Start.GG later changes that value, the row is flagged **NEEDS REVIEW** with what Start.GG now says; choose to keep the local
  value or discard it.
- Once Start.GG agrees with a local value, the local value is dropped and the player follows Start.GG again.
- Payments are a ledger (amount, method, note, who, when) and are never changed by a sync.

Nothing is written back to Start.GG.

## Archive and reports

**Archive** lists the loaded tournament and every archived one, with players, collected and outstanding. Each can be
opened as a **Report** (totals, payments by method and by who took them) or exported as a CSV of players and payments;
tick several to report on or export them together. Archived tournaments are read-only; only admins can remove one.

## Installing and updating

Each release has an installer per platform: `…-win-Setup.exe` for Windows (x64), `…-osx-Setup.pkg` for macOS
(Apple silicon) and an `.AppImage` for Linux (x64). An installed copy checks GitHub for a newer release when it starts
and every hour, downloads it in the background, and shows a **Restart to update** button in the top bar; nothing
restarts until that is pressed. Your data is kept across updates. The builds are not code-signed, so Windows and
macOS warn before the first run.

## Builds

- **CI** tests and packages the app on Windows, macOS and Linux for every pull request and push to `main`.
- **Release**: push a tag like `v1.0.0` to publish a GitHub release with the installers and update packages.
- **Nightly** replaces the `nightly` pre-release each night that `main` has changed. It can also be run by hand.
  An installed nightly updates to the next full release, not to the next nightly.

## Notes

- Data is in the user's local app data folder under `Gatekeeper/` (`GATEKEEPER_DATA` overrides it);
  `GATEKEEPER_URL` overrides the listen address. The Start.GG token and session are stored there unencrypted.
- The web UI is plain HTTP, meant for a trusted local network.
- The database is upgraded on start by EF migrations: after changing `Data.cs`, run
  `dotnet ef migrations add <Name> --project src/Gatekeeper` (needs the `dotnet-ef` tool).
