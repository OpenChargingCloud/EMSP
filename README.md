# EMSP

![The EV charging test environment, the EMSP (EMSP) highlighted](docs/EVChargingTestEnvironment.svg)

One e-mobility service provider speaking OCPI, with a web interface in front
of it: a C# HTTP backend built on [Hermod](https://github.com/Vanaheimr/Hermod)
and the [WWCP OCPI](https://github.com/OpenChargingCloud/WWCP_OCPI) library,
and a frontend of HTML, SCSS and TypeScript bundled by webpack and embedded
into the assembly - so the EMSP is one binary to deploy and needs nothing
installed beside it.

Nothing is rendered on the server. The browser loads one bundle and talks to
the EMSP over a JSON API and one Server-Sent Events stream.

```
  browser  ──  GET  /                            the SPA stub and the bundle
           ──  POST /ext/login                   the session cookie
           ──  GET  /api/v1/configuration        what the EMSP is made of
           ──  GET  /api/v1/ocpi/partners        the roaming partners
           ──  GET  /api/v1/ocpi/tokens          the customers' tokens
           ──  GET  /api/v1/ocpi/locations       what the partners pushed
           ──  GET  /api/v1/logs                 what happened up to now
           ──  GET  /api/v1/events               and everything from now on (SSE)

  a CPO    ──  GET  /ext/versions                where everything else is
           ──  POST /ext/v2.2.1/credentials      the peering
           ──  PUT  /ext/v2.2.1/emsp/locations/… what it operates
           ──  GET  /ext/v2.2.1/emsp/tokens      whom this EMSP vouches for
```

An EMSP is the other end of every roaming agreement. The charge point
operators it is peered with push their locations, tariffs, sessions and
charge detail records into it, ask it whether a customer's token may charge,
and take commands from it. That is what the web interface is for: it is the
one place where somebody can see which partners are registered, what they
sent, and which of the customers' tokens are out there - without reading a
log file over somebody else's shoulder.

Below it is [WWCP_Node](https://github.com/OpenChargingCloud/WWCP_Node): what
every one of these programs is before it is anything in particular - the log,
the configuration file, name resolution and the time, a certificate store, the
accounts, and the HTTP server with the web interface behind it. The vehicle of
[EV](https://github.com/OpenChargingCloud/EV) is one of those with a battery,
the [charging station](https://github.com/OpenChargingCloud/ChargingStation)
one with EVSEs; this EMSP is one with the OCPI endpoints its roaming partners
call, the tokens it hands its customers, and the contracts of its drivers.

What is the EMSP's own on top of the node: its sections of the same
configuration file - `ocpi` and `contracts` - read from the document the node
has already read; the roles its accounts know, which the node makes a group of
at every start; the routes it adds to the node's JSON API below `/api` - the
roaming partners, the tokens and what the partners pushed, and the contracts;
what it says once it is up and what it ends before the server stops; and its
own cards on the Configuration page. What the node does on its own - the
file's sections, the log, the time servers, the certificate store, the
accounts, the port, and the JSON API every node answers, from the status and
the clock to the log and its event stream - is tested once more in
WWCP_Node's own `WWCP_Node_Tests`, against a node of no particular kind.


## Who may open it: `HTTPExtAPI`

The HTTP server of this EMSP carries Hermod's `HTTPExtAPI` - accounts,
groups, organizations and API keys, kept in a directory of its own - at
`/ext`, beside the JSON API at `/api` and the web interface at `/`.

The roles are groups in it, and the names overlap with the other components
on purpose: all of them have `systemadmin` and `viewer`. What does not overlap
is the operator role - a CPO's operator is not an EMSP's - so `emsp` here is
what `cpo` is there. One `HTTPExtAPI` handed to several of these programs
makes an account in `systemadmin` an administrator of every one of them at
once, with each still deciding for itself what a role permits, which is what
[EVChargingTestEnvironment](https://github.com/OpenChargingCloud/EVChargingTestEnvironment)
does with `--shared`.

What a role may do is an operation - `read`, `edit` or `run` - on a
resource: the node's `configuration`, `dns`, `nts`, `certificates`, `ssh` and
`log` - which this EMSP does not ask for, its log asking `configuration:read`,
see below - and the EMSP's `ocpi` (who it is in OCPI, and what the partners
pushed), `partners`, `tokens`, `contracts` and `tickets`. Four roles, when the
configuration file says nothing else:

| Role | May |
|------|-----|
| `driver` | `contracts:run`, `tokens:run` and `tickets:run` - ask for contract certificates, account keys and charging tickets and bring RFID cards of their own, block and take back what they hold, and see what they charged - and nothing else |
| `viewer` | read everything: the configuration, the log, the certificates, and what the partners sent |
| `emsp` | that, and change the name and time servers and test them (`dns`, `nts`: edit, run), issue and take away tokens and let the drivers' cards in or turn them down (`tokens:edit`), see and revoke every contract (`contracts:edit`), and see every account key and ticket and take a key back (`tickets:edit`) |
| `systemadmin` | everything, which adds the roaming partners and the certificates |

`viewer` and `systemadmin` are the node's, the other two are in
`EMSPAccess.cs`. Adding a partner is the highest of these because it hands a
foreign system the right to push into this EMSP and to ask it about its
customers; adding a root is next to it, because it makes this EMSP believe a
server nobody else would; issuing tokens is the daily work. The driver is the
one role nobody hands out: signing up puts an account there, see below.
Seeing everybody's contracts is `contracts:edit` rather than a read, because
which contracts exist says who the customers are, and the viewer reads
everything else.

The configuration file may add roles and say differently what one of them may
do - `"roles": { "support": [ "dns:read", "nts:read" ] }` - see
[WWCP_Node's README](https://github.com/OpenChargingCloud/WWCP_Node#who-may-sign-in).
A role the file widens is widened for everybody in it, the drivers who signed
themselves up included.

The event stream the Logs page follows is one request answered for hours, so
it is asked again, before every entry it is sent and at every heartbeat,
whether whoever opened it would still be let in: the session still there, the
password still the account's, the API key neither taken back nor run out, the
account still one that may sign in and still one that may read the log. A
sign-out in another tab, a new password, a key taken back or an account taken
out of the `emsp` group ends it, and the Logs page does not go on saying
"reconnecting ...": it goes to the sign-in, or says that this account may no
longer read the log. The log files over SFTP, where the file says
`"ssh": { "enabled": true, "sftp": true }`, ask the same: an account that
may not read the log - a driver - is shown no `/logs`.

```csharp
var emsp = new EMSP(HTTPPort: IPPort.Parse(2355));

emsp.HTTPServer     // the one server everything is registered within
emsp.ExtAPI         // the accounts at /ext
emsp.API            // the node's JSON API at /api, with the EMSP's routes
emsp.OCPIAPI        // the library's Common HTTP API: the versions list
emsp.OCPIVersions   // one binding per OCPI version offered
```


## OCPI

The library keeps a Common API per OCPI version - 2.1.1, 2.2.1 and 2.3.0 are
offered unless `ocpi.versions` in the configuration says otherwise - and each
of those has its own roaming partners, its own tokens and its own store of
what the partners sent, because the data structures differ between the
versions. The web interface wants one list of each, so every version answers
the same questions behind `OCPIVersion` and the EMSP puts the answers side by
side. A partner is on exactly one version: the one it was added under, which
is the one it registers on.

**Where the endpoints are.** The library attaches to the `HTTPExtAPI` rather
than to the server, and it builds the URLs it advertises - in the versions
list and in the version details - from the Host header and its own prefix, as
if that API sat at the root of the server. Here it sits at `/ext`. So the OCPI
endpoints are registered directly below the `HTTPExtAPI`, and its root path is
handed to the library as the prefix it puts into the URLs it advertises. Both
then agree, which is what a partner that follows the versions list needs; the
tests say so for every endpoint the version details name.

```
  http://127.0.0.1:2355/ext/versions                    ← the one URL a partner is given
  http://127.0.0.1:2355/ext/versions/2.2.1
  http://127.0.0.1:2355/ext/v2.2.1/credentials
  http://127.0.0.1:2355/ext/v2.2.1/emsp/locations
  http://127.0.0.1:2355/ext/v2.2.1/emsp/tokens
```

Behind a reverse proxy or a public name, `ocpi.externalURL` says what a
partner can reach, and the advertised URLs are built from that.

**The peering, both ways round.** Adding a partner on the Roaming partners
page hands the operator a token, which they give to the partner; the partner
fetches the versions with it and POSTs its credentials, and the library fills
in the rest. Added with the partner's own token and versions URL as well, the
EMSP can go to them instead: the *Register* button fetches their versions,
finds their credentials endpoint and POSTs this EMSP's credentials with a
fresh token for them - and every step of it is in the log. Removing a partner
shuts its token out the moment it is gone; what it pushed stays, because that
is a record and not a setting.

**What a request that fails is told.** A request whose handling throws is
answered OCPI 3000 with HTTP 500 and the request and correlation ids its
caller can quote - nothing of what was thrown, which the library used to send
with its stack trace, at the versions list without a token as well. What was
thrown is an error in the log, tagged `ocpi` and `http`: the request's method
and path, the partner or the address it came from, and both ids - not its
headers, whose `Authorization` is a token.

**What is written down.** The library keeps its partners and its assets in
append-only files of its own, below an `ocpi` directory beside the
configuration file - one set per version - and reads them back at every start;
a line it cannot read is passed over, and an error in the log names the file
and why, not the line. A partner is added, removed or registered only once its
file has taken the line: where it cannot be written, the partner is not added,
stays with its token still opening this EMSP, or is not registered, and each
is answered 500 with why, as the node answers a change its files cannot take -
but for a registration the partner has accepted already. That one is in
effect, the partner uses the new tokens, and it is written down with the next
change the file takes, or when this EMSP stops; the log says so where it still
could not be. A partner that registers here or unregisters meanwhile is
answered OCPI 3000 with HTTP 500, its token as it was. The assets, the tokens
among them, are still written through the library's queue. Nothing about OCPI
is therefore in `configuration.json` but who this EMSP is and which versions
it offers:

```json
{
  "ocpi": {
    "countryCode":  "DE",
    "partyId":      "GDF",
    "name":         "GraphDefined EMSP",
    "website":      "https://open.charging.cloud",
    "versions":     [ "2.1.1", "2.2.1", "2.3.0" ],
    "externalURL":  "https://emsp.example.org",
    "locationsAsOpenData":  false,
    "tariffsAsOpenData":    false,
    "allowDowngrades":      false,
    "transport":            "auto",
    "logging":      { "requests": true, "payloads": false }
  }
}
```

Read once, at the start, and deliberately *not* changeable while running: a
country code and a party identification are what every partner knows this
EMSP by and what it wrote into their credentials, and changing them under a
live registration would not rename the EMSP, it would make it a second one
nobody is registered with.

OCPI 2.3.0 is spoken to a partner over HTTPS with a token, or as messages over
the WebSocket or SSH connection to it. Which of the two is said by `transport`
in the `ocpi` section, and for single partners by `partnerTransports`:

```json
"ocpi": { "transport": "auto", "partnerTransports": { "DE-GEF": "https" } }
```

| `transport` | |
|---|---|
| `auto` | over the WebSocket or SSH connection where there is one, over HTTPS otherwise; the default |
| `https` | over HTTPS with a token alone, whatever connections there are |
| `websocketOrSSH` | over a WebSocket or SSH alone: without a connection nothing is sent, and what was missed is sent once there is one |

It says what this EMSP sends. What a partner sends is answered the way it came:
whether it may come is said by the connections and logins, and by the tokens
handed out. With `websocketOrSSH` there is no registration over HTTPS. OCPI
2.1.1 and 2.2.1 have no messages for all of this, and stay with HTTPS. Read once, at
the start.

A CPO that connects to this EMSP is known by the name it signs in with. A CPO
this EMSP connects to does not say who it is: name its party at the connection,
`"remoteNodeId": "DE-GEF"`, **Which node is there** on the page. What comes over
that connection may change what belongs to this CPO, and nothing else. A
connection that names no party is taken to be of the only CPO this EMSP knows. As
soon as there are two, nothing is read or changed over it; only a card may still
be asked about at the moment it is used.

**2.3.0 like the others.** The library keeps the data of a CPO that pushes on
2.3.0 apart from this EMSP's own parties, as it does on 2.2.1, so its
locations, sessions and charge detail records are taken there too, and the
version details of every version name the EMSP modules alone. A configuration
that names its versions keeps them: one written for 2.1.1 and 2.2.1 alone is
not given 2.3.0.


## What it can be told

| Page | What it changes | Permission |
|------|-----------------|------------|
| Welcome (`/`, signed out) | nothing - the way in for a driver, and for root | nobody signed in |
| Charging | nothing - where one charged with one's cards and contracts, and what it cost | `tokens:run` or `contracts:run` |
| RFID cards | a card of one's own - entered, blocked and let charge again, removed; every driver's, let in or turned down, for the operator | `tokens:run`, `tokens:edit` |
| Profile | a driver's name, e-mail address and password; deleting the account | a driver's own account |
| Configuration | nothing - it answers "what am I running" | `configuration:read` |
| DNS client | the name servers, how they are asked and what their certificates are held to; a lookup, of all of them or of one | `dns:edit`, `dns:run` |
| NTS client | the time servers, what their certificates are held to, and the rules for believing them; a synchronisation, and a test of one server | `nts:edit`, `nts:run` |
| SSH server | whether the command line is served over SSH, on which port, and whether passwords open it - in effect at once; its host key, who is connected, the keys of the accounts and what it offers | `ssh:edit` |
| Your account (the name at the foot of the menu) | your own name, e-mail address and how to reach you; your API keys and SSH keys - added, switched off and on, removed | your own account, whatever the role - a driver's too |
| Certificates | the roots this EMSP believes and the servers it recognises - certificates alone, no private key | `certificates:edit` |
| Identities | who this EMSP is as a client, each with its private key | `certificates:edit` |
| OCPI | nothing - who this EMSP is, and where its endpoints are | `ocpi:read` |
| Roaming partners | who may call this EMSP, and the peering with them | `partners:edit`, `partners:run` |
| Tokens | what this EMSP handed its customers | `tokens:edit` |
| Contracts | a contract certificate of one's own; every contract, for the operator | `contracts:run`, `contracts:edit` |
| Keys & tickets | an account key of one's own, certified and taken back; a charging ticket signed with it; every driver's keys and tickets, for the operator | `tickets:run`, `tickets:edit` |
| Locations, Tariffs, Charging sessions, Charge detail records | nothing - what the partners pushed | `ocpi:read` |
| Logs | nothing - it reads | `configuration:read` |


## Name servers and time servers

Both are the node's rather than the EMSP's: the `dns` and `nts` sections of
the configuration file (`--config <file>`), read and written the way every one
of these programs reads and writes them, so that a file written for a
charging station, a vehicle or a CSMS says the same to an EMSP, and one file
can be copied between them:

```json
{
  "dns": { "enabled": true, "servers": [ { "address": "9.9.9.9" } ], "useCache": true },
  "nts": { "groups": { "legal": {
             "enabled": true, "servers": [ "ptbtime1.ptb.de", "ptbtime2.ptb.de",
                                           "ptbtime3.ptb.de", "ptbtime4.ptb.de" ],
             "minServers": 2 } } }
}
```

What their keys are, what each of them is when the file says nothing, and how
a group of time servers is asked, agreed on and held to its certificates is
written down once, in
[WWCP_Node's README](https://github.com/OpenChargingCloud/WWCP_Node#name-resolution-and-the-time).
What a section does not mention is left as it is, and a section that is
missing leaves everything as the EMSP was built. So is a third section,
`certificates`, which says where the node keeps its certificate store:
`certificates/` beside the configuration file unless it says otherwise - see
[below](#certificates-and-where-they-live).

What the EMSP adds is the way in. Its DNS client and NTS client pages read and
change the two sections through `/api/v1/configuration/dns` and
`/api/v1/configuration/nts`, and ask from there. The DNS page asks all the
name servers at once, the way the EMSP resolves anything else, or one of them
alone from its own row. The NTS page asks the whole group with "Sync now", the
way the clock check does, or one server with the Test of its row - the name,
the TLS handshake and what the server's certificate claims, down to the root
CA it ends at and that root's SHA-256 fingerprint, the key exchange and the
authenticated request, each step timed. Neither steps the clock.

A time server, and a name server asked over TLS or HTTPS, can be held to a
certificate or a root, and the pages are where that is said: a server's dialog
takes SHA-256 fingerprints one to a line, adds the one the server showed last
or one the certificate store keeps for it with a click, and says what a
mismatch comes to and whether the server is held to what it is first believed
with. Its row says what was made of its certificate the last time - believed,
used although it did not match, or refused, and why - what it is held to, and
when it showed another certificate than before. A lookup on the DNS page says
the same of every certificate it met. What a server was last believed with is
kept in `known-servers.json` beside the configuration file, pinned or not, so
that another certificate is noticed after a restart as well.

The whole list goes to the EMSP at every save, so every server goes with what
it is held to, and the pages' `ntsServers.ts`, `dnsServers.ts` and `pins.ts`
are where that is decided and tested: a list sent without the pins of the
servers nobody touched would let go of them, the ones learned on first use
included. What is learned is written into a server's entry at the first key
exchange or handshake after a save, mostly with the page still open, so every
server the page loaded also goes with what the page showed it held to, under
`pinsAsShown`: the next save keeps what was learned in between, and still
takes away a pin that was shown and removed there. A name server switched to a
transport that shows no certificate lets go of its pins when it is saved - the
EMSP would refuse them - and its row says so first. Holding a server to a fingerprint is the operator's, with the rest
of the server (`dns:edit`, `nts:edit`): a pin cannot make the EMSP believe a
certificate that chains to nothing this machine or its store holds, and what
goes into the store stays the administrators'.

A page holding what has not been saved - a list of name servers edited on
screen, the rules of the group typed and not sent - asks before it is left,
whether by its own Reload, by the menu or by the browser. And every request a
page makes has a deadline: a lookup or a test is given as long as the name
servers or the time servers may take, and fifteen seconds on top, and anything
else fifteen seconds to read and thirty to write, after which the page says
that the EMSP did not answer instead of waiting as long as the browser will.

The check runs by itself every `nts.checkEverySeconds`, the first one a minute
after starting. A new interval, and switching NTS off or on, reach a running
check at once. What the clock is worth - the time, against which group it was
checked and how many of it had to answer, how long ago and how far off, and
whether all of that adds up to legal time and why not - is served at
`GET /api/v1/clock`, where every node has it, and is the first card of the NTS
page.


## Certificates, and where they live

Everything this EMSP believes, everything it presents and every server it
recognises is in one store - WWCP_Node's `CertificateStore`, a directory of
files with an `index.json` beside them - and is addressed by a short handle
rather than by a path. Two pages show it and change it, through
`/api/v1/certificates`: **Certificates**, the roots and the server
certificates, never with a private key - an upload there leaves a key out and
says where it goes; and **Identities**, who the EMSP is as a client, each
with its key.

Seven kinds, in three groups. A **root** is what this EMSP believes, any
number of each switched on at once: `tlsRoot` for a server it connects to - a
time server, or a name server over TLS or HTTPS - beside the roots of the
machine it runs on; `clientRoot` for a client connecting to it; and the three
roots of Plug & Charge, `v2gRoot`, `moRoot` and `oemRoot`, kept apart because
one bag of roots would let an OEM root vouch for a contract. A **TLS
identity** - `tlsIdentity` - is who it is as a client, with its private key. A
**server certificate** - `tlsServer` - is neither: what a server shows, kept
so that the server can be held to it by its fingerprint, and never with a
private key. The TLS roots and the server certificates are what the EMSP uses
today; the others are kept, and nothing here checks a chain against them or
presents one yet. What only a vehicle holds - its own certificate, its
contracts, its provisioning certificate, the one it checks a tariff with - is
refused. The seven are `EMSP.StoredCertificateKinds`.

A TLS root and a server certificate are told what they are for: the time
servers (`nts`), the name servers (`dns`), or - with nothing said - every use.
The Certificates page asks at the upload and again with **Uses**, because one
root may vouch for both, and a root kept for the name servers alone vouches for
no time. A TLS identity is who the EMSP is as a client and is offered no
listener; a server's identity - `tlsServerIdentity`, offered the listeners a
kind of node names - is not kept, since an EMSP names none. So the page offers
an identity nothing of its own. Any certificate may still be marked with a
usage made up, for a configuration or code to name later - nothing here acts
on it.

One certificate may be kept as several kinds - a TLS root and a server
certificate, say - each switched on and told its uses on its own. The page has
three tabs: the certificates by usage, every certificate once, and the upload,
where certificates are pasted or files dropped, looked into before anything
goes in (`POST /api/v1/certificates/inspect`), and kept as every kind ticked.

The store holds private keys **unencrypted**: a PKCS#12 is opened with its
password once, at import, and written back without one. The file system is what
guards them, and the EMSP says so at every start and at every import.

Reading the store is `certificates:read`, which every role but the driver has.
Changing it is `certificates:edit`, which only the administrators have unless
the configuration file says otherwise.

The contract PKI is not in it and does not go into it. The MO root the
contracts are signed below and the two sub-CAs under it carry their private
keys, which a store of roots to believe must never hold: they stay in `pki/`,
see below.


## Contract certificates: the mobility operator's side of Plug & Charge

A contract certificate is what a vehicle presents at a charging station
instead of a card: an eMAID, a public key, and the signature of a mobility
operator the charge point operator trusts. This EMSP is that mobility
operator. At its first start it makes an MO root with two sub-CAs below it,
built to the profiles of the ISO 15118 PKI builder - so that a station and
its CSMS see from this EMSP what they see from the reference hierarchies of
the test environment - and keeps them below `pki/mo/` beside the
configuration, private keys and all. A root made afresh would invalidate
every contract ever issued, so a directory that is there but incomplete is an
error at the start and never a reason to make a new one.

`pki/`, `ocpi/` with the partners and their tokens, and `cards/` are the
account's the EMSP runs under alone - 0700 on Unix, on Windows a protected
list of that account, SYSTEM and the administrators - made so at every
start, so that what an earlier version left open is taken back. Where the
file system cannot, the log warns and the EMSP starts all the same. What
the node below keeps, `accounts/`, `logs/`, `certificates/` and `ssh/`, it
keeps so itself.

```
  driver's browser                          EMSP
  ────────────────                          ────
  POST /ext/auth/signup                 →   an account, in the driver group
  WebCrypto: a P-256 key pair, kept here
  a PKCS#10 request, signed with it     →   POST /api/v1/contracts { csr }
                                        ←   the certificate to a fresh eMAID,
                                            the two sub-CAs, the MO root
  a PKCS#12 of key + certificate + sub-CAs,
  encrypted with a password of the driver's   → the vehicle's certificate store
  mo-root.pem                                  → the vehicle's and the CPO's trust
```

**The key never leaves the browser.** The EMSP checks that the request is
signed with the key it carries - the proof that whoever sent it holds the
private half - refuses anything but secp256r1, which is the one curve a
vehicle signs its authorization with, and takes nothing else from the
request: the subject is its own to decide. The common name is the eMAID
without separators, `DEGDFC12345678X`, which is what a vehicle reads out of
it; people and OCPI read it with hyphens, `DE-GDF-C12345678-X`. The check
digit is ISO 15118-1 Annex H, and `EMAId` calculates and checks it.

**Every contract is a token.** The eMAID goes into the tokens of every OCPI
version this EMSP speaks, of type `OTHER`, so that a roaming partner that
asks about it gets the answer the certificate already gave. Revoking a
contract takes the tokens with it; the certificate stays on disk, as a
record, below `pki/contracts/` beside `index.json`, which says whom each one
belongs to. There is no CRL and no OCSP: a CPO that wants to know asks the
EMSP over OCPI, which is what it does for every other token. What the
registry cannot write down does not happen: a contract it could not write down
is not handed out, and a revocation it could not leaves the contract and its
token good. Both are answered 500, as the node answers a change its files
cannot take; the log says which file and why.

**Signing up** is Hermod's own opt-in `SelfSignUpAPI` - `POST
/ext/auth/signup` with a username, an e-mail address and a password - which
makes an account and signs it in. What this EMSP adds, through the API's
`OnSignedUp`, is where the account lands: in the EMSP's organization, so
that the sign-in door opens for it tomorrow, and in the `driver` group, so
that it may ask for contracts and look at nothing else - not the
configuration, not the log, not the partners.

```json
{
  "contracts": {
    "selfSignUp":    true,
    "validityDays":  730
  }
}
```

Read once, at the start. Without the section anybody may sign up and a
contract is good for two years, which is what the ISO 15118-2 profile gives
one.

**On the bench.** The vehicle imports the PKCS#12 as its contract and
`mo-root.pem` as an MO root - on its Certificates page, or with
`--import-certificate moRoot=mo-root.pem --import-certificate
contract=contract-DEGDF….p12 --certificate-password …` on the command line
of [EVCLI](https://github.com/OpenChargingCloud/EVCLI). The charging station
and its CSMS have to hold the same MO root to accept the contract;
`GET /api/v1/contracts/mo-root.pem` and the file the console names at every
start are where to get it.


## Drivers: their organization, their cards, what they charged

`/` welcomes whoever is not signed in: a driver is shown the way to sign up or
in, and whoever runs this EMSP how `root` signs in - with the password the
first start printed. Signed in, it sends an operator to the configuration and
a driver to what they charged.

A driver who signs up lands in the organization **EVDrivers**, made with the
first one, apart from the organization `EMSP` that `root` and whoever runs
this EMSP are in, and in the `driver` group.

**RFID cards.** A driver enters a card by its UID - the hex digits a reader
shows, 4 to 10 bytes, with or without colons - and a label. It opens nothing
until the operator lets it in on the RFID cards page; then it is a token of
type `RFID` on every OCPI version this EMSP speaks, made out to the contract
`<country>-<party>-C<UID>` - `DE-GDF-C04A2B3C4D5E6F7` - valid and `ALLOWED`. Turned down instead, it gets no token,
and its driver sees why. A card that charges may be blocked by its driver -
lost, say - or by the operator: its token stays, invalid and `BLOCKED`, which
is what a partner reads of it and what a partner asking about it is told,
until it is let charge again. Removed, its token goes with it. A UID that is
another driver's card, or a token nobody brought, is refused; and another
driver's card is answered 404, as one that does not exist. The cards are kept
in `cards/index.json` beside the configuration file, rewritten whole at every
change.

```
POST   /api/v1/cards                  {"uid", "label"}     tokens:run
GET    /api/v1/cards                                       one's own; every driver's with tokens:edit
POST   /api/v1/cards/{uid}/approve    {"whitelist"}        tokens:edit
POST   /api/v1/cards/{uid}/reject     {"reason"}           tokens:edit
POST   /api/v1/cards/{uid}/block                           its driver, or tokens:edit
POST   /api/v1/cards/{uid}/unblock                         its driver, or tokens:edit
DELETE /api/v1/cards/{uid}                                 its driver, or tokens:edit
```

**What a driver charged** - `GET /api/v1/charging` - is what the partners
pushed with one of the driver's cards or contracts in it: the sessions and
the charge detail records whose token UID or contract (`cdr_token` from OCPI
2.2 on, `auth_id` in 2.1.1) is one of their cards or one of their eMAIDs, each
in the same few words whatever its version - when, where, how much energy,
what it cost.

**Leaving.** On the Profile page a driver changes their name, e-mail address
and password - at the HTTPExt API, which keeps them - and deletes their
account: `POST /api/v1/me/delete` with their username typed again takes back
every contract, takes away every card, takes the account out of its
organization and deletes it. Only a driver leaves this way; an account that
looks after this EMSP is deleted by an administrator.


## Account keys and charging tickets

A driver may have any number of **account keys**: long-term keys that say
"this is me" and open nothing on their own. The Keys & tickets page makes one
in the browser and sends its PKCS#10 signing request -
`POST /api/v1/account-keys` with `{"csr", "label"}`; any app may send its own -
and this EMSP signs a certificate to the account below its **account CA**, good
for two years from a minute before it was made, `digitalSignature` and nothing
else. The page saves the key, encrypted with a password the driver chooses
(PKCS#8, PBES2, PBKDF2-HMAC-SHA256, AES-256-CBC, as OpenSSL reads it), and the
certificate as one PEM file. A driver takes a key back with
`POST /api/v1/account-keys/{id}/revoke`; leaving takes every key back.

**Signature algorithms.** Every key here - the account keys, the ticket keys,
the account CA and the ticket issuer - is, by default, a composite of
**ML-DSA-44 and Ed25519**: one key of both, whose signature is valid only where
both halves are, so that a quantum computer has to break ML-DSA as well as a
classical attacker Ed25519 - `id-MLDSA44-Ed25519-SHA512`
(1.3.6.1.5.5.7.6.39) of [RFC 10073](https://www.rfc-editor.org/rfc/rfc10073)
in X.509, COSE algorithm -58 of
[draft-ietf-jose-pq-composite-sigs](https://datatracker.ietf.org/doc/draft-ietf-jose-pq-composite-sigs/),
requested there and not yet registered. A public key is 1344 bytes, a
signature 2484. **ES256** - ECDSA on P-256, what this EMSP made before - is
accepted only where the configuration lists it:

```json
{
  "contracts": {
    "signatureAlgorithms": [ "ML-DSA-44-Ed25519", "ES256" ]
  }
}
```

The list is what an account key and a ticket key may be of; the first in it is
what this EMSP makes its own keys of. Without the section the composite alone
is accepted: an account key on P-256 made before is then refused, and so is
every ticket asked for with it - list ES256 for as long as drivers still have
them. The browser makes keys of the first algorithm of the list it knows; the
composite is [noble](https://paulmillr.com/noble/)'s ML-DSA and Ed25519
(`@noble/post-quantum`, `@noble/curves`) in the browser and Bouncy Castle's
under [Styx](https://github.com/Vanaheimr/Styx)'s `CompositeMLDsa` on the
server, both checked against the vectors of the RFC.

A **charging ticket** says that whoever holds a key may charge - between two
moments, within limits, under conditions - on this EMSP's word, without
saying who that is. The format, the start and stop requests and test vectors
are specified in the whitepaper
[Charging Tickets](https://github.com/OpenChargingTechnology/Whitepapers/blob/master/ChargingTickets/README.md).
It is a COSE_Sign (RFC 9052, CBOR tag 98) whose payload is a CBOR map:

```
{
  "typ":        "ChargingTicket",
  "v":          3,
  "id":         h'16 random bytes',
  "emsp":       "DE*GDF",
  "key":        { 1: 7, 3: -58, -1: h'1344 bytes' },    ; the ticket's key, a COSE_Key of ML-DSA-44-Ed25519
  "nbf":        1791560000,                             ; seconds since 1970
  "exp":        1791646400,
  "limits":     { "kW": 22, "minutes": 120, "kWh": 40 }, ; each optional
  "conditions": { "current": "AC", "countries": ["DE"], ; each optional
                  "cpos": ["DE*GEF"], "evses": ["DE*GEF*E2*1"] }
}
```

**Conditions** say where a charge with the ticket may be made. Every one given
has to hold, and within a list one entry is enough; `"AC"` or `"DC"` holds at
an EVSE whose connectors are all of that current. A condition this EMSP does
not know is refused - it does not sign the ticket, and does not start a
charge with it - and so is an empty map or list. This EMSP checks them when a
charge is started, at the EVSE the request names, from the locations its CPO
pushed; a start where one does not hold is refused with 409, and nothing goes
to the CPO.

Whoever manages the tokens may **require** conditions:
`contracts.ticketConditions` in the configuration for every ticket, and
`POST /api/v1/drivers/{id}/conditions` with `{"current", "countries", "cpos",
"evses"}` (null for "this EMSP's") for one account, condition by condition
over this EMSP's. A request that does not name them, or names more than they
allow, is refused: this EMSP adds nothing to what the driver signed. The
driver sees them on the Keys & tickets page, which offers them.

Everything is written in version 3, whose key may be of any algorithm this
EMSP accepts - an AKP key of the composite, or `{ 1: 2, -1: 1, -2: h'x', -3:
h'y' }` on P-256 where ES256 is listed. Version 2 is the same with a key on
P-256 alone. A request of version 1 - without conditions - is still signed
while `contracts.acceptTicketsV1` is true, the default for now, with a warning
in the log; set it to false once every app writes version 2 or later.

1. The driver's browser makes a key pair for this ticket alone and writes
   the payload - deterministic CBOR, the body's protected header
   `{3: "application/charging-ticket+cbor"}`.
2. It signs it twice, each key in its own algorithm: with the ticket key -
   kid `"ticket"`, which shows it holds it - and with one of the driver's
   account keys - kid the SHA-256 of its certificate, which shows whose it
   is - and sends it:
   `POST /api/v1/tickets` with `{"request": "<base64>"}`, or as
   `application/cose`.
3. This EMSP checks the ticket - for this EMSP, not over, beginning no more
   than five minutes in the past, good for 30 days at the most, an id never
   seen - and both signatures, the account key's against an account
   certificate of the account that asks, good at that moment.
4. It takes the account's signature off, signs the ticket with its **ticket
   issuer's** key - kid the SHA-256 of its certificate - and answers with the
   ticket signed by the ticket key and by itself, the payload unchanged. Of
   the composite, a ticket is some 6.5 KB: its key and two signatures of 2484
   bytes; a request, a ticket or a start this EMSP reads is 16 KiB at the
   most.

The page saves the ticket (`ticket-<id>.cose`) and the ticket's key, encrypted
with a password of its own. A charge point operator who holds the ticket
issuer's certificate - `GET /api/v1/tickets/issuer.pem`, or the file the
console names at the first start - believes the ticket, and lets whoever
proves to hold its key charge within its limits; it learns nothing of the
driver. This EMSP keeps whose each ticket is, and which account key asked
for it - for billing a charge and stopping a ticket that is misused - and
nobody else is told.

The account CA and the ticket issuer are made at the first start and kept
below `pki/accounts/` and `pki/tickets/` beside the configuration, with the
account certificates and an index of the tickets signed: a composite key as
`account_ca.ml-dsa-44-ed25519.key.pem` and `.cert.pem`, a key on P-256 in the
files without the suffix it was kept in before. A ticket issuer is made of
every algorithm listed, the first of them signing; a ticket signed by any of
them is believed, so that the tickets signed before ES256 was put second stay
good until they are over.

**Signing in with an account key.** An account key also signs its driver in,
without a password - in the browser, and in an app:

- `POST /api/v1/auth/key/challenge`, by anybody: `{"challenge": 32 bytes in
  Base64, "expires", "emsp", "algorithms"}`, good once and for a minute.
- `POST /api/v1/auth/key/login` with `{"request": "<base64>"}`, or as
  `application/cose`: a COSE_Sign of `application/key-login+cbor`, signed
  once by the account key - kid the SHA-256 of its certificate, alg that of
  the key - over `{"typ": "KeyLogin", "v": 1, "emsp": "DE*GDF", "challenge":
  h'32 bytes', "at": seconds}`. This EMSP takes the challenge - an answer
  given twice finds none - checks the certificate valid and of an algorithm
  it accepts, and the signature its key's, and signs the account in as the
  password does: the account as `/ext/auth/me` has it and the two cookies of
  a session of the HTTPExt API.

Ten challenges and answers a minute from one address at the most. Taking the
certificate back ends every session its key opened; the password's stay. It
also takes back the tickets the key asked for that are not over: they were
made on the same phone.

**For a station offline.** A station that decides on a ticket by itself, not
asking this EMSP, needs to hold beforehand what this EMSP would tell it. Both
are given to anybody:

- `GET /api/v1/tickets/issuers`: `{"emsp", "statusLifetime", "issuers"}`,
  each issuer with its `algorithm`, the `kid` its signatures name, whether
  it `signs` now, and its certificate as `pem`.
- `GET /api/v1/tickets/status`: the **status list** of the tickets, as
  `application/cose` - a COSE_Sign of `application/ticket-status+cbor`,
  signed by the ticket issuer, over `{"typ": "TicketStatus", "v": 1, "emsp",
  "iat", "exp", "revoked": [the 16-byte ids of the tickets taken back that
  are not over, sorted]}`. It is signed anew when a ticket is taken back and
  when half its time is over, and believed for a day - or as many hours as
  the configuration says:

```json
{
  "contracts": {
    "ticketStatusHours": 24
  }
}
```

From 1 to 168 hours: a station offline starts no charge by itself on a list
that is over, so a ticket taken back charges there no longer than that. The
paper [Charging Tickets](https://github.com/OpenChargingTechnology/Whitepapers/tree/master/ChargingTickets),
section 10, says the rest - what a station checks, and how a ticket reaches
it over NFC or BLE.

**Shown at a station, the phone offline.** A CPO whose station reaches it asks
this EMSP in real time: OCPI's `POST tokens/{id}/authorize?type=APP_USER`, on
2.2.1 and 2.3.0 - or the message `AuthorizeToken` over a line -, the ticket's id
as the uid, and `charging_ticket` and `start_request` in Base64 beside
`location_id` and `evse_uids`. The start request is of version 2, with the
station's challenge, which the CPO checks. Allowed is one charge, for that CPO
at the EVSE its holder signed for: asked again there, this EMSP answers with the
same `authorization_reference`; asked anywhere else, or for a ticket that was
started on already, with `NOT_ALLOWED`. The start is written down before it is
allowed - `GET /api/v1/tickets/{id}` has it as `"authorized"` -, and the ticket is
not started through this EMSP any more; its holder may stop the session here
once the phone is online again. The paper's section 10.12 has every check.

**The roots of the CPOs, for a phone offline.** The app proves a station's
challenge by the root of its CPO, there and then, offline too; this EMSP
hands out the roots of the CPOs it knows, to the apps of its accounts
alone - they are public keys, but the list tells with whom this EMSP peers.
An app reads them with its tickets, and again with every status list:

- `GET /api/v1/tickets/operators`: `{"operators": [{"cpo": "DE*GEF",
  "roots": [{"kid", "subject", "notAfter", "pem"}]}]}`, the `kid` the
  SHA-256 of the certificate in hex, as the issuers' are. A root is believed
  until its `notAfter`, and not after: those that are over are handed out no
  longer, and whoever manages the roaming partners sees them as `"over"`.
- `POST /api/v1/tickets/operators` with `{"cpo", "pem"}`: a root, one
  certificate of an authority, told by whoever manages the roaming partners -
  learned where this EMSP learns of the CPO, its OCPI peering or a roaming
  network that attests the CPO and its keys, as OCPI carries no roots yet.
  201 where it is new, 200 where the CPO held it already.
- `DELETE /api/v1/tickets/operators/{cpo}/roots/{kid}`: a root forgotten.
  They are kept in `operators/roots.json` beside the tickets.

The page **CPO roots**, below the roaming partners, shows them to whoever
may look at the partners, and tells and forgets them for whoever may manage
the partners. A CPO removed as a roaming partner takes its roots with it:
the apps are given the roots of the CPOs this EMSP peers with, and the
removal says so.

The tickets an app keeps for a station offline are all of one kind, the
**offline profile**, which `GET /api/v1/tickets` names as `"offline"`:
`{"limits", "validityDays", "count", "notBefore": "startOfDayUTC"}` - or
`null`, where no limit of energy or time applies, as a station offline
starts on no ticket without one. A ticket may begin at the start of the day
in UTC, so that its `nbf` does not tell the second it was asked for. The
profile is the configuration's, each value no higher than the account's own
limits; where it says nothing, the ticket limits:

```json
{
  "contracts": {
    "offlineTickets": { "maxKWh": 20, "maxValidityDays": 7, "maxOpenTickets": 3 }
  }
}
```

A ticket **started on twice** - at two stations offline, both before they
learned of the other - had its key copied: the app never does that. This
EMSP pays both charges, as the ticket promised, and takes back every open
ticket of the account, the one used twice among them, so that the next
status list names them. It learns of it from two CDRs whose token is the
ticket's id - all 32 hex digits, in either case; or the idTag of OCPP 1.6,
this EMSP's party and the id (`DE*GDF*3f2a…`, 39 characters, wider than
1.6's CiString20 on purpose); or the first 20 hex digits alone, which a
station of 1.6 may still send -, or earlier, from a CSMS that saw the ticket
in the transactions of two of its stations:

- `POST /api/v1/tickets/doubleUses` with `{"ticketId", "emsp", "uses": [two
  or more, each as the CSMS says it]}`, sent by a charge point operator with
  the OCPI token this EMSP gave it, as it is or in Base64. A report of the
  same ticket again, as a third use comes in, takes back what was issued
  since.
- `GET /api/v1/tickets/doubleUses`: what this EMSP learned of, and what it
  took back for it - for whoever manages everybody's tickets. It is kept in
  `doubleUses/doubleUses.jsonl` beside the tickets.

The holder of a ticket **starts and stops** a charge with it through this
EMSP:

- `POST /api/v1/tickets/{id}/start` with `{"ticket", "request"}` in Base64:
  the ticket as this EMSP issued it - it keeps no ticket's bytes - and a
  start request, a COSE_Sign of `application/start-request+cbor` signed by
  the ticket's key alone: `{"typ": "StartRequest", "v": 1, "ticket":
  SHA-256 of the ticket, "evse": "DE*GEF*E1*1", "at": seconds, "nonce": 16
  bytes}`. The ticket has to be signed by this EMSP's ticket issuer, issued
  to whoever asks and good now; the request taken within five minutes of
  this EMSP's clock, its nonce once. This EMSP makes a token of this start
  alone (`T-` and 16 hex digits) and an authorization reference, adds its
  signature - kid the SHA-256 of the ticket issuer's certificate, `token`,
  `authRef` and `iat` in its protected header, the request's bytes as they
  came - and sends OCPI START_SESSION to the CPO whose pushed locations
  hold that EVSE: the token as APP_USER, whitelist NEVER, its uid and
  contract id the token itself, and beside it `charging_ticket` and
  `start_request`. Only where the CPO answers ACCEPTED does it answer 200
  with `{"request", "token", "authRef"}`; 400 for a request it refuses, 409
  for an EVSE it does not know or a CPO on OCPI 2.1.1, which has no
  authorization reference, 502 where the CPO did not accept.
- `POST /api/v1/tickets/{id}/stop` with `{"ticket", "start", "request"}`:
  the start as this EMSP countersigned it, and a stop request of
  `application/stop-request+cbor` naming it (`"start"`: its SHA-256). It
  goes out as STOP_SESSION of the session the CPO reported for that
  authorization reference, countersigned with the same token and
  reference, `stop_request` beside it.

- `GET /api/v1/tickets/{id}`, for the account the ticket was issued to
  alone - anybody else's, like one never issued, is 404: from when until
  when, and its starts, the newest first. Each with `start` (the SHA-256 of
  the start as this EMSP countersigned it, lower-case hex), `token`,
  `authRef`, `evse` as the request named it, `state` (`sent`, `started`,
  `refused`, `failed`, `stopped`, `ended` or `expired`), `startedAt`,
  `endedAt`; `result` and `stopResult`, the CPO's CommandResults of the two
  commands with when this EMSP took them; and `session` and `cdr`, what the
  CPO pushed for the authorization reference, as OCPI writes them. A
  CommandResult other than ACCEPTED makes the start `failed`. The library
  keeps CommandResults in memory alone: this EMSP sends each command under
  an id of its own, and writes a result down with the start as soon as it
  sees it - asked, or every minute.

The token is good while the ticket is, and blocked once the session is
over: at the stop, where the CPO reports it COMPLETED, or where the ticket
runs out - looked at every minute. And it is good at the EVSE of its start
alone, for the CPO it went to: a real-time authorisation of it at another
location or EVSE, or one that names no location, is answered NOT_ALLOWED.
The starts and the nonces are kept below `pki/tickets/starts/`.

CBOR and COSE are [Styx](https://github.com/Vanaheimr/Styx)'s
(`org.GraphDefined.Vanaheimr.Illias`), the same an app can write its ticket
requests with: `COSESign.Sign` for the first signature, `AddSignature` for
each further one, `Verify` per signature. What is signed are the bytes as they
came, so how a browser encoded a map changes nothing that is checked; a map
that names a key twice is refused.


## Running it

```
dotnet run --project EMSPCLI
```

in [EMSPCLI](https://github.com/OpenChargingCloud/EMSPCLI), which is the
command line that builds one and the submodules it is built from.

At the first start there are no accounts, so the EMSP makes one up - `root`,
under `accounts/` beside the configuration - and prints its password once.
Then open http://127.0.0.1:2355/ and sign in. Signing in happens at Hermod's
HTTPExt API, mounted under `/ext` - the same door the other components use.
A driver signs up at http://127.0.0.1:2355/signup instead.

Recommended for the first start: bring `root` your own SSH key, for the
command line over SSH -

```
dotnet run --project EMSPCLI -- --authorize-ssh-key root=C:\Users\you\.ssh\id_ed25519.pub
```

Without it, the first start makes up a key pair for `root` and prints its
private key once, below the password, from `-----BEGIN OPENSSH PRIVATE KEY-----`
to the END line, to be saved as a file only you can read. See
[EMSPCLI](https://github.com/OpenChargingCloud/EMSPCLI) for signing in with it.

Whoever signs in over SSH gets the command line of the EMSP, whichever program
runs it: the commands every node has, `syncNTS` among them, and beside them
whatever only an EMSP can be told - nothing yet. It is this library's,
`EMSPCLI` in `EMSP/CommandLine/`, and not the program's, so that an EMSP in the
test environment can be told the same as one run by EMSPCLI. A command of the
EMSP's goes beside it, as a class built from an `EMSPCLI`, and is found there:
`EMSPTests/CommandLineTests.cs` says so of every one.

Port 2355, beyond the ports the other OpenChargingCloud boxes use - a vehicle
2347, a charging station 2348 and 2349, a local controller 2350, a CSMS 2351
and its OCPP ports up to 2354 - because all of them are routinely tried out on
the same bench.


## Building

`dotnet build` builds the frontend too: `EMSP.csproj` runs `npm ci` (only when
`Frontend/node_modules` is missing, or older than `package.json` or
`package-lock.json` - a pull that brought a new dependency, say) and
`npm run build` (only when something under `Frontend/src` changed, or under
WWCP_Node's), then embeds every file of `Frontend/dist` as a manifest resource
named `cloud.charging.open.EMSP.HTTPRoot.<path>` - which is what Hermod's
`EmbeddedContentSource` reads and `MapSinglePageApplication` serves.

What every kind of node shows alike is WWCP_Node's, in its `Frontend/src`:
the frame with its menu, the start, the sign-in, the Logs page and what an
address without a page says; the DNS and the NTS page, with what a server's
certificate is held to, and the certificate store; the tagged template the
pages are written in, the router, the base path, what the stub's `<meta>` tags
say, the question before a page's changes are left behind; the client of the
JSON API every node has - its requests, their deadlines and what a page is told
when no answer comes - the log a page follows, who is signed in, the helpers
the pages format and save with; and the stylesheet. It is imported as
`@node/...`: webpack's alias and the tsconfig's `paths` find it beside the EMSP
in `libs/`, and it is bundled into the EMSP's own bundle - the files of the
WWCP_Node this EMSP pins, as with the C#. What stays in the EMSP's `Frontend`
is its own: `main.ts`, one `startNode()` with the EMSP's menu, its pages and
the words of its sign-in and of its certificate store; the pages themselves; in
`api/client.ts` its resources, its status and configuration, the kinds its
store keeps, the sign-up, and its OCPI and contract routes, on top of the
node's; and in `styles/app.scss`, below the node's stylesheet, what only the
EMSP's own pages need. The page itself is the node's `index.html`, which the
EMSP's webpack names the EMSP into: its title, what it is, and the version of
its frontend.

```
dotnet build                            the whole thing
dotnet build -p:SkipFrontendBuild=true  backend only, reusing the existing dist/
npm run watch     (in Frontend/)        rebuild the bundle as it is edited
npm run typecheck (in Frontend/)        tsc --noEmit
```


## The tests

```
dotnet test libs/EMSP/EMSPTests
```

They start real EMSPs and talk to them over HTTP the way a browser does - and
the way a CPO does: the versions list is fetched, every endpoint the version
details advertise is probed, a partner is added and signs in with the token
it was given, pushes a location and sees it turned away once it was removed;
a token is issued and fetched by a CPO; and the EMSP registers with a stub
CPO of three routes, which records what it was told, and the stub registers
with the EMSP. A partner added, removed or registered, in either direction,
while the file of its version cannot be written is answered 500, and nothing
changed, then or at the next start - but for a registration the partner
accepted, which is kept and written down later. A request whose handling
throws tells its caller no more than its ids, and the log the rest; a line of
a partners' file the next start cannot read is passed over, and in that
start's log; and an EMSP whose stop fails says so, writes out what the
library holds all the same, and closes its port.

What every node answers alike - the sign-in, the status and the clock, the
configuration, name resolution and the time servers, the log and its event
stream, stopping with browsers watching, the certificate store and the web
interface - is not tested here but in WWCP_Node's conformance suite,
`WWCP_Node_TestKit`, which `EMSPConformance` runs against an EMSP - the same
tests for every kind of node - and what a node does below its API, in
`WWCP_Node_Tests`. What stays here is what only an EMSP says: its OCPI and its
contracts, its sections, its roles and what they may do, the kinds its store
keeps and what each is for, and that its log and its clock are the
operator's.

Each test gets an EMSP of its own, on a port the operating system has just
confirmed is free and with its own directory for the files an EMSP writes. It
is started through the kit's `TestPorts.StartedOnFreshPorts`: where another
test run on the same machine took that port before the EMSP could bind it,
the EMSP is made again on a fresh port and started again, rather than the
test failing over something that says nothing about the EMSP. The stub CPO
binds port 0, so that its port is chosen as it is bound, and tells the EMSP
the one it got.
**They never touch the network**: the time client is switched off before each
EMSP is built, the DNS client is only ever asked what it is configured as, and
the stub CPO listens on the loopback address. The tests of what the `dns` and
`nts` sections do build EMSPs that are never started, or switch name
resolution off, so that nothing is asked of anybody; and what a time server's
certificate is said to be is tested on certificates made on the spot.

The web interface's own test is `src/pages/pages.test.ts`, which holds the
EMSP's own pages to the rules of WWCP_Node's `test/pages.ts`: a page with a
form holds what is typed into it, so that leaving the page or its Reload asks
first, draws itself anew after a save through `keepDrafts`, which keeps what
is typed into its other forms, and reads every number with `numberField`;
every page links through `toURL`, so that a link stays below the base the
EMSP is served under, and takes its look from the stylesheet, as the policy
it is served with lets no style of a page's own through; and what somebody
may not do, a page says through `mayButNot`, which names no role as the one
that would do - which roles there are, and what each may, is the
configuration file's to say. The sign-up is no draft, as the sign-in is none.
What a certificate of each kind may be told it is for, what the NTS and the
DNS page tell the EMSP when a server is added, edited, deleted or held to a
certificate, what a page asks before work that was not saved is left behind,
what it says when the EMSP does not answer, and the log it follows are tested
with the rest of what every node shows alike, in WWCP_Node's `Frontend`.

```
npm test            (in Frontend/)   node --test over src/**/*.test.ts
npm run typecheck:test               the tests' own type check
```

`npm test` loads WWCP_Node's `Frontend/test/resolve.ts` first, which tells Node
where `@node/...` is, as the alias tells webpack.


## The clock and the log

Both are the WWCP node's, and so the same as in the CSMS and for the same
reasons: `EMSP` takes a `TimeProvider` as its last constructor parameter and
hands it to the node, which hands it to everything that asks what time it is;
the clock is checked against its group of time servers every fifteen minutes
and never set from the answer; and every entry of the log carries a timestamp,
a level and tags - `ocpi`, `partner`, `credentials`, `tokens`, `locations`,
`sessions`, `cdrs`, `dns`, `nts`, `web`, `auth`, ... - that the Logs page
filters on. The entries about the EMSP itself are tagged `emsp`, and an EMSP
given a directory for its log files - EMSPCLI gives it `logs/` - writes one
per UTC day there, `emsp-2026-09-25.log`, with every entry down to the debug
ones.

A program that reads commands on the same console - EMSPCLI does - hands the
log a way to write around the line being typed, so that an entry arriving
mid-word neither lands inside the command nor waits for it:

```csharp
emsp.ShareConsoleWith(cli.WriteBlock);   // line off, entry whole, line back
```


## Your participation

This software is Open Source under the **Affero GPL 3.0 license**.
We appreciate your participation in this ongoing project, and your help to
improve it and the e-mobility ICT in general. If you find bugs, want to
request a feature or send us a pull request, feel free to use the normal
GitHub features to do so. For this please read the Contributor License
Agreement carefully and send us a signed copy or use a similar free and
open license.
