/*
 * Copyright (c) 2014-2026 GraphDefined GmbH <achim.friedland@graphdefined.com>
 * This file is part of EMSP <https://github.com/OpenChargingCloud/EMSP>
 *
 * Licensed under the Affero GPL license, Version 3.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.gnu.org/licenses/agpl.html
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

#region Usings

using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;

using Newtonsoft.Json.Linq;

using NUnit.Framework;

using cloud.charging.open.EMSP.Configuration;
using cloud.charging.open.EMSP.Drivers;

using TicketLimits = cloud.charging.open.EMSP.Drivers.TicketLimits;
using cloud.charging.open.EMSP.Tickets;

#endregion

namespace cloud.charging.open.EMSP.Tests
{

    /// <summary>
    /// An EMSP that lets in no account by itself: an account that signs up
    /// waits for the operator, may be suspended and let in again, has limits
    /// for its charging tickets, and is handed cards and app identifications.
    /// </summary>
    /// <remarks>
    /// Over HTTP, the way a browser does it. The EMSP lets in nobody by itself,
    /// its tickets promise 20 kWh at the most, and a driver holds one ticket
    /// that is not over at a time.
    /// </remarks>
    public class DriverAccountTests : AEMSPTests
    {

        #region Data

        private const String  UID  = "04A2B3C4D5E6F7";

        #endregion

        #region Configuration

        protected override JObject Configuration
        {
            get
            {
                var configuration = TestEMSPs.Offline;
                configuration["ocpi"]       = new JObject(new JProperty("versions", new JArray("2.1.1", "2.2.1", "2.3.0")));
                configuration["contracts"]  = new JObject(
                                                  new JProperty("approveDrivers",  true),
                                                  new JProperty("ticketLimits",    new JObject(
                                                                                       new JProperty("maxKWh",          20),
                                                                                       new JProperty("maxOpenTickets",  1)
                                                                                   ))
                                              );
                return TestEMSPs.AcceptingES256(configuration);
            }
        }

        #endregion


        #region AnAccountThatSignedUpWaitsAndMayDoNothingUntilLetIn()

        /// <summary>
        /// An account that signed up may sign in and see that it waits, and
        /// brings no card, asks for no key, ticket or contract until the
        /// operator lets it in - and then does.
        /// </summary>
        [Test]
        public async Task AnAccountThatSignedUpWaitsAndMayDoNothingUntilLetIn()
        {

            using var alice    = await SignedUp("alice");
            using var root     = await SignedIn();

            var cards          = await GetJSON(alice, "/api/v1/cards");
            var card           = await alice.PostAsync("/api/v1/cards", JSONBody(new JProperty("uid", UID)));
            var app            = await alice.PostAsync("/api/v1/cards", JSONBody(new JProperty("app", true)));
            var key            = await alice.PostAsync("/api/v1/account-keys", JSONBody(new JProperty("csr", CSR())));
            var contract       = await alice.PostAsync("/api/v1/contracts", JSONBody(new JProperty("csr", CSR())));
            var listByDriver   = await alice.GetAsync ("/api/v1/drivers");
            var waiting        = await GetJSON(root, "/api/v1/drivers");
            var cardsWaiting   = EMSP.Cards.All.ToArray();
            var keysWaiting    = EMSP.AccountCertificates.All.ToArray();

            var letIn          = await root.PostAsync("/api/v1/drivers/alice/activate", JSONBody());
            var again          = await root.PostAsync("/api/v1/drivers/alice/activate", JSONBody());
            var cardAfterwards = await alice.PostAsync("/api/v1/cards", JSONBody(new JProperty("uid", UID)));
            var keyAfterwards  = await alice.PostAsync("/api/v1/account-keys", JSONBody(new JProperty("csr", CSR())));

            Assert.Multiple(() => {

                Assert.That(cards["account"]?.Value<String>("state"),               Is.EqualTo("pending"));
                Assert.That(cards["account"]?.Value<String>("message"),             Does.Contain("waits"));
                Assert.That(card.    StatusCode,                                    Is.EqualTo(HttpStatusCode.BadRequest), "a card of an account that waits");
                Assert.That(app.     StatusCode,                                    Is.EqualTo(HttpStatusCode.BadRequest), "an app identification of an account that waits");
                Assert.That(key.     StatusCode,                                    Is.Not.EqualTo(HttpStatusCode.Created), "an account key of an account that waits");
                Assert.That(contract.StatusCode,                                    Is.Not.EqualTo(HttpStatusCode.Created), "a contract of an account that waits");
                Assert.That(cardsWaiting,                                           Is.Empty, "the cards of an account that waits");
                Assert.That(keysWaiting,                                            Is.Empty, "the account keys of an account that waits");

                Assert.That(listByDriver.StatusCode,                                Is.EqualTo(HttpStatusCode.Forbidden), "a driver sees no other drivers");
                Assert.That(waiting.Value<Boolean>("approveDrivers"),               Is.True);
                Assert.That(waiting.Value<Int32>("waiting"),                        Is.EqualTo(1));
                Assert.That(waiting["drivers"]?[0]?.Value<String>("id"),            Is.EqualTo("alice"));
                Assert.That(waiting["drivers"]?[0]?.Value<String>("state"),         Is.EqualTo("pending"));
                Assert.That(waiting["drivers"]?[0]?.Value<String>("email"),         Is.EqualTo("alice@example.org"));
                Assert.That(waiting["drivers"]?.Select(driver => driver.Value<String>("id")), Has.No.Member("root"), "whoever looks after the EMSP is no driver");

                Assert.That(letIn.         StatusCode,                              Is.EqualTo(HttpStatusCode.OK));
                Assert.That(again.         StatusCode,                              Is.EqualTo(HttpStatusCode.Conflict), "let in already");
                Assert.That(cardAfterwards.StatusCode,                              Is.EqualTo(HttpStatusCode.Created));
                Assert.That(keyAfterwards. StatusCode,                              Is.EqualTo(HttpStatusCode.Created));
                Assert.That(EMSP.AccountStateOf("alice"),                           Is.EqualTo(DriverAccountState.Active));

            });

        }

        #endregion

        #region ASuspendedAccountsCardsAreBlockedAndItsTicketsTakenBack()

        /// <summary>
        /// Suspended: the cards that charged are blocked on every version, the
        /// ticket it held is taken back and on the list of those taken back,
        /// and it gets no ticket. Let in again: the cards charge again, and
        /// the ticket stays taken back.
        /// </summary>
        [Test]
        public async Task ASuspendedAccountsCardsAreBlockedAndItsTicketsTakenBack()
        {

            using var alice        = await SignedUp("alice");
            using var root         = await SignedIn();

            await LetIn(root, "alice");

            var handed             = await root.PostAsync("/api/v1/cards", JSONBody(new JProperty("owner", "alice"), new JProperty("uid", UID)));
            Assert.That(handed.StatusCode, Is.EqualTo(HttpStatusCode.Created), await handed.Content.ReadAsStringAsync());

            var (account, id, _)   = await TicketTests.AccountKey(alice);
            using var ticketKey    = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var ticket             = TicketTests.Ticket(ticketKey, MaxKWh: 20);
            var issued             = await AskForTicket(alice, ticket, ticketKey, account, id);
            Assert.That(issued.StatusCode, Is.EqualTo(HttpStatusCode.Created), await issued.Content.ReadAsStringAsync());

            var bySelf             = await root.PostAsync("/api/v1/drivers/root/suspend", JSONBody());
            var suspended          = await root.PostAsync("/api/v1/drivers/alice/suspend", JSONBody(new JProperty("reason", "Unpaid bills.")));
            var whileSuspended     = await TokensOf(root, UID);
            var revoked            = await GetJSON(alice, "/api/v1/tickets/revoked");
            var mine               = await GetJSON(alice, "/api/v1/cards");

            using var otherKey     = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var refused            = await AskForTicket(alice, TicketTests.Ticket(otherKey, MaxKWh: 10), otherKey, account, id);

            var letInAgain         = await root.PostAsync("/api/v1/drivers/alice/activate", JSONBody());
            var afterwards         = await TokensOf(root, UID);

            Assert.Multiple(async () => {

                Assert.That(bySelf.   StatusCode,                                     Is.EqualTo(HttpStatusCode.Conflict), "nobody suspends their own account");
                Assert.That(suspended.StatusCode,                                     Is.EqualTo(HttpStatusCode.OK), await suspended.Content.ReadAsStringAsync());
                Assert.That(whileSuspended.Select(token => token.Value<Boolean>("valid")), Is.All.False);
                Assert.That(whileSuspended,                                           Has.Length.EqualTo(3));
                Assert.That(revoked["revoked"]?.Select(entry => entry.Value<String>("id")), Is.EqualTo(new[] { ticket.IdText }));
                Assert.That(mine["account"]?.Value<String>("state"),                  Is.EqualTo("suspended"));
                Assert.That(mine["account"]?.Value<String>("message"),                Does.Contain("Unpaid bills."));
                Assert.That(refused.StatusCode,                                       Is.EqualTo(HttpStatusCode.BadRequest), "no ticket for a suspended account");

                Assert.That(letInAgain.StatusCode,                                    Is.EqualTo(HttpStatusCode.OK));
                Assert.That(afterwards.Select(token => token.Value<Boolean>("valid")), Is.All.True, "the cards the suspension blocked charge again");
                Assert.That(EMSP.IssuedTickets.All.Single().Status(DateTimeOffset.UtcNow), Is.EqualTo("revoked"), "a ticket taken back stays taken back");

            });

        }

        #endregion

        #region TheOperatorHandsADriverACardThatChargesAtOnce()

        /// <summary>
        /// The operator hands a driver a card: let in at once, an RFID token on
        /// every version - and only to a driver whose account is let in, with a
        /// UID nobody has, by somebody who may manage the tokens.
        /// </summary>
        [Test]
        public async Task TheOperatorHandsADriverACardThatChargesAtOnce()
        {

            using var alice    = await SignedUp("alice");
            using var root     = await SignedIn();

            var waitingOwner   = await root. PostAsync("/api/v1/cards", JSONBody(new JProperty("owner", "alice"),  new JProperty("uid", UID)));
            await LetIn(root, "alice");

            var byDriver       = await alice.PostAsync("/api/v1/cards", JSONBody(new JProperty("owner", "alice"),  new JProperty("uid", UID)));
            var nobody         = await root. PostAsync("/api/v1/cards", JSONBody(new JProperty("owner", "nobody"), new JProperty("uid", UID)));
            var toRoot         = await root. PostAsync("/api/v1/cards", JSONBody(new JProperty("owner", "root"),   new JProperty("uid", UID)));
            var handed         = await root. PostAsync("/api/v1/cards", JSONBody(new JProperty("owner", "alice"),  new JProperty("uid", UID), new JProperty("label", "From the counter")));
            var twice          = await root. PostAsync("/api/v1/cards", JSONBody(new JProperty("owner", "alice"),  new JProperty("uid", UID)));

            var mine           = await GetJSON(alice, "/api/v1/cards");
            var tokens         = await TokensOf(root, UID);

            Assert.Multiple(async () => {

                Assert.That(waitingOwner.StatusCode,                         Is.EqualTo(HttpStatusCode.BadRequest), "a card for an account that waits");
                Assert.That(byDriver.    StatusCode,                         Is.EqualTo(HttpStatusCode.Forbidden),  "a driver hands out no cards");
                Assert.That(nobody.      StatusCode,                         Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That(toRoot.      StatusCode,                         Is.EqualTo(HttpStatusCode.BadRequest), "whoever looks after the EMSP is no driver");
                Assert.That(handed.      StatusCode,                         Is.EqualTo(HttpStatusCode.Created), await handed.Content.ReadAsStringAsync());
                Assert.That(twice.       StatusCode,                         Is.EqualTo(HttpStatusCode.BadRequest), "the UID is somebody's already");

                Assert.That(mine["cards"]?.Count(),                          Is.EqualTo(1));
                Assert.That(mine["cards"]?[0]?.Value<String>("state"),       Is.EqualTo("active"));
                Assert.That(mine["cards"]?[0]?.Value<String>("label"),       Is.EqualTo("From the counter"));
                Assert.That(mine["cards"]?[0]?.Value<String>("decidedBy"),   Is.EqualTo("root"));
                Assert.That(tokens.Select(token => token.Value<String>("type")),  Is.All.EqualTo("RFID"));
                Assert.That(tokens,                                          Has.Length.EqualTo(3));

            });

        }

        #endregion

        #region ADriverAsksForAnAppIdentificationNobodyHas()

        /// <summary>
        /// A driver without a card asks for an identification for an app: a UID
        /// the EMSP makes up, waiting like a card, and let in an APP_USER from
        /// OCPI 2.2 on - and OTHER on 2.1.1, which has no APP_USER.
        /// </summary>
        [Test]
        public async Task ADriverAsksForAnAppIdentificationNobodyHas()
        {

            using var alice  = await SignedUp("alice");
            using var root   = await SignedIn();

            await LetIn(root, "alice");

            var first        = await alice.PostAsync("/api/v1/cards", JSONBody(new JProperty("app", true), new JProperty("label", "My phone")));
            var firstBody    = JObject.Parse(await first.Content.ReadAsStringAsync());
            var second       = await alice.PostAsync("/api/v1/cards", JSONBody(new JProperty("app", true)));
            var secondBody   = JObject.Parse(await second.Content.ReadAsStringAsync());

            var uid          = firstBody["card"]?.Value<String>("uid") ?? "";

            var approved     = await root.PostAsync($"/api/v1/cards/{uid}/approve", JSONBody());
            var tokens       = await TokensOf(root, uid);

            Assert.Multiple(async () => {

                Assert.That(first.StatusCode,                                Is.EqualTo(HttpStatusCode.Created), firstBody.ToString());
                Assert.That(firstBody["card"]?.Value<String>("kind"),        Is.EqualTo("app"));
                Assert.That(firstBody["card"]?.Value<String>("state"),       Is.EqualTo("requested"));
                Assert.That(firstBody["card"]?.Value<String>("label"),       Is.EqualTo("My phone"));
                Assert.That(uid,                                             Does.Match("^[0-9A-F]{16}$"));
                Assert.That(secondBody["card"]?.Value<String>("uid"),        Is.Not.EqualTo(uid), "each one of its own");

                Assert.That(approved.StatusCode,                             Is.EqualTo(HttpStatusCode.OK), await approved.Content.ReadAsStringAsync());
                Assert.That(tokens.ToDictionary(token => token.Value<String>("version")!, token => token.Value<String>("type")),
                            Is.EquivalentTo(new Dictionary<String, String?> { ["2.1.1"] = "OTHER", ["2.2.1"] = "APP_USER", ["2.3.0"] = "APP_USER" }));

            });

        }

        #endregion

        #region ATicketBeyondTheLimitsIsRefused()

        /// <summary>
        /// A ticket that names no energy, or more than 20 kWh, is refused; one
        /// of 20 kWh is signed; a second while the first is open is refused,
        /// and signed once the first is taken back. The operator gives a driver
        /// limits of their own over the EMSP's.
        /// </summary>
        [Test]
        public async Task ATicketBeyondTheLimitsIsRefused()
        {

            using var alice        = await SignedUp("alice");
            using var root         = await SignedIn();

            await LetIn(root, "alice");

            var (account, id, _)   = await TicketTests.AccountKey(alice);

            async Task<(HttpResponseMessage Answer, ChargingTicket Ticket)> Ask(Decimal? MaxKWh)
            {
                using var key  = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                var ticket     = TicketTests.Ticket(key, MaxKWh: MaxKWh);
                return (await AskForTicket(alice, ticket, key, account, id), ticket);
            }

            var (noEnergy,  _)       = await Ask(null);
            var (tooMuch,   _)       = await Ask(25);
            var (enough,    first)   = await Ask(20);
            var (secondOne, _)       = await Ask(10);

            var byOperator           = await root.PostAsync($"/api/v1/tickets/{first.IdText}/revoke", JSONBody());
            var revokedAgain         = await alice.PostAsync($"/api/v1/tickets/{first.IdText}/revoke", JSONBody());
            var (afterRevoke, _)     = await Ask(10);

            var ownLimits            = await root.PostAsync("/api/v1/drivers/alice/limits", JSONBody(new JProperty("maxKWh", 30), new JProperty("maxOpenTickets", 5)));
            var badLimits            = await root.PostAsync("/api/v1/drivers/alice/limits", JSONBody(new JProperty("maxKWh", -1)));
            var (withOwnLimits, _)   = await Ask(25);
            var drivers              = await GetJSON(root, "/api/v1/drivers");

            Assert.Multiple(async () => {

                Assert.That(noEnergy. StatusCode,   Is.EqualTo(HttpStatusCode.BadRequest), "a ticket that names no energy promises all of it");
                Assert.That(await noEnergy.Content.ReadAsStringAsync(), Does.Contain("20 kWh"));
                Assert.That(tooMuch.  StatusCode,   Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That(enough.   StatusCode,   Is.EqualTo(HttpStatusCode.Created), await enough.Content.ReadAsStringAsync());
                Assert.That(secondOne.StatusCode,   Is.EqualTo(HttpStatusCode.BadRequest), "one open ticket at a time");

                Assert.That(byOperator.  StatusCode, Is.EqualTo(HttpStatusCode.OK), "whoever may manage the tickets takes anybody's back");
                Assert.That(revokedAgain.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
                Assert.That(afterRevoke. StatusCode, Is.EqualTo(HttpStatusCode.Created), "a ticket taken back is no open ticket");

                Assert.That(ownLimits.    StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(badLimits.    StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That(withOwnLimits.StatusCode, Is.EqualTo(HttpStatusCode.Created), await withOwnLimits.Content.ReadAsStringAsync());
                Assert.That(drivers["drivers"]?[0]?["limits"]?.Value<Decimal>("maxKWh"),   Is.EqualTo(30m));
                Assert.That(drivers["drivers"]?[0]?["ownLimits"]?.Value<Int32>("maxOpenTickets"), Is.EqualTo(5));

            });

        }

        #endregion

        #region NobodyElseTakesADriversTicketBack()

        [Test]
        public async Task NobodyElseTakesADriversTicketBack()
        {

            using var alice        = await SignedUp("alice");
            using var bob          = await SignedUp("bobby");
            using var root         = await SignedIn();

            await LetIn(root, "alice");
            await LetIn(root, "bobby");

            var (account, id, _)   = await TicketTests.AccountKey(alice);
            using var key          = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var ticket             = TicketTests.Ticket(key, MaxKWh: 20);
            var issued             = await AskForTicket(alice, ticket, key, account, id);

            var byBob              = await bob.  PostAsync($"/api/v1/tickets/{ticket.IdText}/revoke", JSONBody());
            var byAlice            = await alice.PostAsync($"/api/v1/tickets/{ticket.IdText}/revoke", JSONBody());
            var listed             = await GetJSON(alice, "/api/v1/tickets");

            Assert.Multiple(() => {
                Assert.That(issued. StatusCode,                               Is.EqualTo(HttpStatusCode.Created));
                Assert.That(byBob.  StatusCode,                               Is.EqualTo(HttpStatusCode.NotFound), "somebody else's ticket is none of theirs");
                Assert.That(byAlice.StatusCode,                               Is.EqualTo(HttpStatusCode.OK));
                Assert.That(listed["tickets"]?[0]?.Value<String>("status"),   Is.EqualTo("revoked"));
                Assert.That(listed["tickets"]?[0]?.Value<String>("revokedBy"), Is.EqualTo("alice"));
            });

        }

        #endregion


        #region TheRecordsAreThereAfterARestart()

        [Test]
        public void TheRecordsAreThereAfterARestart()
        {

            var directory  = Path.Combine(Directory, "drivers-again");
            var first      = new DriverAccountRegistry(directory);
            var record     = new DriverAccount("alice", DriverAccountState.Suspended, DateTimeOffset.Parse("2026-12-03T12:00:00Z"), "root", "Unpaid bills.",
                                               [ UID ], new TicketLimits(MaxKW: 11, MaxKWh: 20.5m, MaxOpenTickets: 2));

            Assert.That(first.TryPut(null, record, out var error, out _), Is.True, error);

            var again      = new DriverAccountRegistry(directory);

            Assert.Multiple(() => {
                Assert.That(again.TryGet("ALICE", out var read),  Is.True, "an account's name in any case");
                Assert.That(read!.State,                          Is.EqualTo(DriverAccountState.Suspended));
                Assert.That(read. Reason,                         Is.EqualTo("Unpaid bills."));
                Assert.That(read. BlockedCards,                   Is.EqualTo(new[] { UID }));
                Assert.That(read. Limits,                         Is.EqualTo(record.Limits));
                Assert.That(read. Since,                          Is.EqualTo(record.Since));
            });

        }

        #endregion

        #region TheContractsSectionSaysWhatItMeans(JSON)

        [TestCase("""{ "approveDrivers": "yes" }""")]
        [TestCase("""{ "ticketLimits": 5 }""")]
        [TestCase("""{ "ticketLimits": { "maxKWh": 0 } }""")]
        [TestCase("""{ "ticketLimits": { "maxValidityDays": 31 } }""")]
        [TestCase("""{ "ticketLimits": { "maxOpenTickets": 1.5 } }""")]
        public void AContractsSectionThatSaysNothingSensibleIsRefused(String JSON)
        {
            Assert.That(ContractsConfiguration.TryParse(JObject.Parse(JSON), out _, out var error), Is.False);
            Assert.That(error, Is.Not.Null.And.Contains("contracts"));
        }

        [Test]
        public void AContractsSectionIsWrittenAsItWasRead()
        {

            var json = JObject.Parse("""{ "approveDrivers": true, "ticketLimits": { "maxKW": 22.5, "maxKWh": 40.5, "maxMinutes": 120, "maxValidityDays": 7, "maxOpenTickets": 3 } }""");

            Assert.That(ContractsConfiguration.TryParse(json, out var configuration, out var error), Is.True, error);
            Assert.That(JToken.DeepEquals(configuration!.ToJSON(), json), Is.True, configuration.ToJSON().ToString());

        }

        #endregion


        #region (private) SignedUp(Username) / LetIn(Root, Username)

        private async Task<HttpClient> SignedUp(String Username)
        {

            var http      = Anonymous();

            var response  = await http.PostAsJsonAsync("/ext/auth/signup", new {
                                                                                username     = Username,
                                                                                email        = $"{Username}@example.org",
                                                                                password     = "correct horse battery staple",
                                                                                displayName  = Username
                                                                            });

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created), await response.Content.ReadAsStringAsync());

            return http;

        }

        private static async Task LetIn(HttpClient Root, String Username)
        {
            var letIn = await Root.PostAsync($"/api/v1/drivers/{Username}/activate", JSONBody());
            Assert.That(letIn.StatusCode, Is.EqualTo(HttpStatusCode.OK), await letIn.Content.ReadAsStringAsync());
        }

        #endregion

        #region (private static) AskForTicket(...) / TokensOf(Root, UID) / CSR()

        private static Task<HttpResponseMessage> AskForTicket(HttpClient      HTTP,
                                                              ChargingTicket  Ticket,
                                                              ECDsa           TicketKey,
                                                              ECDsa           AccountKey,
                                                              String          AccountKeyId)

            => HTTP.PostAsync("/api/v1/tickets",
                              JSONBody(new JProperty("request", Convert.ToBase64String(TicketTests.Request(Ticket, TicketKey, AccountKey, Convert.FromHexString(AccountKeyId))))));

        private static async Task<JObject[]> TokensOf(HttpClient Root, String UID)

            => [.. (await GetJSON(Root, "/api/v1/ocpi/tokens"))["tokens"]!.
                       OfType<JObject>().
                       Where(token => token.Value<String>("uid") == UID)];

        private static String CSR()
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            return new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=whoever", key, HashAlgorithmName.SHA256).CreateSigningRequestPem();
        }

        #endregion

    }


    /// <summary>
    /// An EMSP whose file says nothing of letting drivers in: an account is let
    /// in the moment it signs up, as before.
    /// </summary>
    public class DriverAccountDefaultTests : AEMSPTests
    {

        [Test]
        public async Task AnAccountIsLetInAtOnceWhereTheFileSaysNothing()
        {

            var http      = Anonymous();
            var response  = await http.PostAsJsonAsync("/ext/auth/signup", new {
                                                                                username     = "alice",
                                                                                email        = "alice@example.org",
                                                                                password     = "correct horse battery staple",
                                                                                displayName  = "alice"
                                                                            });

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created), await response.Content.ReadAsStringAsync());

            using var root  = await SignedIn();

            var cards       = await GetJSON(http, "/api/v1/cards");
            var drivers     = await GetJSON(root, "/api/v1/drivers");
            var entered     = await http.PostAsync("/api/v1/cards", JSONBody(new JProperty("uid", "04A2B3C4D5E6F7")));

            Assert.Multiple(() => {
                Assert.That(EMSP.ApproveDrivers,                              Is.False);
                Assert.That(cards["account"]?.Value<String>("state"),         Is.EqualTo("active"));
                Assert.That(drivers.Value<Int32>("waiting"),                  Is.Zero);
                Assert.That(drivers["drivers"]?[0]?.Value<String>("state"),   Is.EqualTo("active"));
                Assert.That(drivers["limits"]?.Value<Int32>("maxValidityDays"), Is.EqualTo(30), "no limits but the longest a ticket may ever be good for");
                Assert.That(entered.StatusCode,                               Is.EqualTo(HttpStatusCode.Created));
            });

        }

    }

}
