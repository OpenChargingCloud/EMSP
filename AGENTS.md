# Working on EMSP

EMSP is an E-Mobility Service Provider in C# on .NET 11: the drivers' side of
OCPI roaming, with contracts, cards, charging tickets, a JSON API and a web
interface. It is a library. [EMSPCLI](https://github.com/OpenChargingCloud/EMSPCLI)
starts it, builds and tests it, and holds the libraries it needs in its `libs/`;
this repository has no CI of its own. What an EMSP does is in
[README.md](README.md). Use English for code, comments, documentation and commit
messages, and German with the maintainer.

## Find the right file

| Area | Where |
| --- | --- |
| The EMSP, one topic per file | `EMSP/EMSP.*.cs` |
| The JSON API, one topic per file | `EMSP/HTTPAPI/EMSPHTTPAPI.*.cs` |
| Roles and what they may do | `EMSP/EMSPAccess.cs` |
| What the configuration file holds | `EMSP/Configuration/` |
| Contract certificates and their CAs | `EMSP/Contracts/` |
| Driver accounts and RFID cards | `EMSP/Drivers/` |
| Issuing, starting, limiting and taking back tickets | `EMSP/Tickets/` |
| The OCPI versions behind one interface | `EMSP/OCPI/` |
| Commands of the prompt | `EMSP/CommandLine/` |
| The web interface (TypeScript, SCSS, lit-html, webpack) | `EMSP/Frontend/` |
| Tests, an EMSP for tests, a stub CPO | `EMSPTests/` |

What every kind of node has alike is
[WWCP_Node](https://github.com/OpenChargingCloud/WWCP_Node)'s, the shared web
pages (`@node/...`) included. The format of tickets is WWCP_Core's
(`WWCP_CoreData/ChargingTickets`), as stations and apps read them too. OCPI is
WWCP_OCPI's. **Fix a defect where it is, not here.**

## Rules to keep

**Access**

- A new route says which permission it needs (`TryAuthorize`, `EMSPAccess`), and
  comes with a test of who is refused.
- A driver who asks for another driver's card, key or ticket gets the same 404 as
  for one that does not exist.
- Tokens, private keys and passwords go neither into the log nor into an answer
  that does not exist to hand them out.

**What is kept**

- **The MO root, the account CA and the ticket issuers below `pki/` are made once
  and kept.** Code that makes one anew where one is there but cannot be read
  makes every contract and ticket worthless. Refuse to start instead.
- Files holding secrets are readable by their owner alone: use WWCP_Node's
  `OwnerOnly`.
- **What could not be written down did not happen**: answer 500 and leave the
  state as it was, then and at the next start. A registration the partner has
  accepted is the one exception.
- A new file an EMSP writes belongs into the `.gitignore` of EMSPCLI, with the
  reason.

**Tickets**

- They follow the paper
  [Charging Tickets](https://github.com/OpenChargingTechnology/Whitepapers/tree/master/ChargingTickets).
  Name the section in the comment. Where code and paper part, say so.
- A reader refuses a ticket with a key it does not know. A new key in a ticket
  therefore locks out every station that is not updated: ask first.

**Web interface**

- A form keeps what is typed as a draft, numbers are read with `numberField`,
  links go through `toURL`, looks come from the stylesheet, and what somebody may
  not do is said with `mayButNot`. A new page with a form goes into `withForms`
  in `src/pages/pages.test.ts`, which holds it to these rules.
- TypeScript stays at 6.x: ts-loader 9 does not build with 7.

## Build and test

You need the .NET 11 SDK and Node.js 22.12 or newer. Work in a checkout of
EMSPCLI, and run this in its root:

```sh
dotnet build libs/EMSP/EMSPTests/EMSPTests.csproj --configuration Release
dotnet test libs/EMSP/EMSPTests/EMSPTests.csproj --configuration Release --no-build
npm --prefix libs/EMSP/EMSP/Frontend run typecheck
npm --prefix libs/EMSP/EMSP/Frontend run typecheck:test
npm --prefix libs/EMSP/EMSP/Frontend test
```

- The build runs `npm ci` and webpack when their inputs changed.
  `-p:SkipFrontendBuild=true` skips that and embeds the old `dist/`.
- `--no-build` tests the last build that succeeded. Check the build first.
- **No test talks to the network.** Build EMSPs with `TestEMSPs`, whose time
  client is off, and derive a fixture from `AEMSPTests`.
- Never write a port down. An EMSP started by hand goes through
  `TestPorts.StartedOnFreshPorts`, which makes it anew when a port was taken.
- Read JSON holding timestamps with `DateParseHandling.None`, and parse them with
  `CultureInfo.InvariantCulture`. Otherwise a test passes in English and fails in
  German.
- What every node answers alike is tested by WWCP_Node's test kit, which
  `EMSPConformance` runs. Do not test it again here.

## Style

Follow the file you are in: block-scoped namespaces, `#region` per member,
framework type names (`String`, `Boolean`, `UInt32`), aligned declarations,
nullable reference types and XML documentation. New files start with the AGPL
header. A comment says why, not what. Messages are whole sentences.

## Prepare the change

- Add a test that fails without the change, and update [README.md](README.md)
  with the behaviour.
- Commit and push only when the maintainer asks for it. Sign commits, and stage
  files by path, never `git add -A`: several sessions may work in this checkout.
- Push to all three remotes and check each one: `origin` (GitHub), `git1` and
  `git2`. Then advance the pin in EMSPCLI.
- State which checks you ran, on which platform, and which you left out.
