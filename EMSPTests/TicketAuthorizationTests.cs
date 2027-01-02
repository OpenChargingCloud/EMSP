/*
 * Copyright (c) 2014-2027 GraphDefined GmbH <achim.friedland@graphdefined.com>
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
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

using Newtonsoft.Json.Linq;

using NUnit.Framework;

using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;

using org.GraphDefined.Vanaheimr.Illias;

using cloud.charging.open.EMSP.Tickets;
using org.GraphDefined.Vanaheimr.COSE;
using org.GraphDefined.Vanaheimr.MetrologicalCBOR;

#endregion

namespace cloud.charging.open.EMSP.Tests
{

    /// <summary>
    /// A charging ticket shown at a station by a phone that is offline, while
    /// the station reaches its CSMS: the CPO asks this EMSP with OCPI's
    /// POST tokens/{uid}/authorize, the uid the ticket's id, the ticket and the
    /// start request of version 2 beside the location - and may start on it
    /// once, at the EVSE its holder signed for.
    /// </summary>
    public partial class TicketStartTests
    {

        #region ATicketShownAtAStationStartsOneCharge(Version)

        /// <summary>
        /// Allowed at the EVSE of the start request, with an authorization
        /// reference; the same one where the CPO asks again, and where the
        /// holder signs again at the same EVSE before a session was reported.
        /// Nowhere else, and not through this EMSP either. Its holder sees the
        /// session, and once online again stops it.
        /// </summary>
        [TestCase("2.2.1")]
        [TestCase("2.3.0")]
        public async Task ATicketShownAtAStationStartsOneCharge(String Version)
        {

            await using var cpo          = await StubCPO.Start(Version);
            using var partner            = await PeeredWith(cpo, Version);

            using var alice              = await SignedUp("alice");
            var (ticketKey, ticket, id)  = await IssuedTicket(alice);
            using var _                  = ticketKey;

            var start                    = StartRequestAtAStation(ticket, ticketKey, EVSEId);
            var allowed                  = await ShownAt(partner, Version, id.ToLowerInvariant(), ticket, start);
            var data                     = allowed["data"];
            var authRef                  = data?.Value<String>("authorization_reference");

            Assert.Multiple(() => {
                Assert.That(allowed.Value<Int32>("status_code"),              Is.EqualTo(1000), allowed.ToString());
                Assert.That(data?.Value<String>("allowed"),                   Is.EqualTo("ALLOWED"), allowed.ToString());
                Assert.That(authRef,                                          Does.Match("^[0-9a-f]{32}$"));
                Assert.That(data?["token"]?.Value<String>("uid"),             Is.EqualTo(id).IgnoreCase);
                Assert.That(data?["token"]?.Value<String>("contract_id"),     Is.EqualTo(id).IgnoreCase, "the contract id says something of the account");
                Assert.That(data?["token"]?.Value<String>("type"),            Is.EqualTo("APP_USER"));
                Assert.That(data?["token"]?.Value<String>("whitelist"),       Is.EqualTo("NEVER"));
                Assert.That(data?["location"]?.Value<String>("location_id"),  Is.EqualTo(Location));
                Assert.That(allowed.ToString(),                               Does.Not.Contain("alice"));
            });

            var again                    = await ShownAt(partner, Version, id, ticket, start);
            var signedAgain              = StartRequestAtAStation(ticket, ticketKey, EVSEId);
            var onceMore                 = await ShownAt(partner, Version, id, ticket, signedAgain);
            var elsewhere                = await ShownAt(partner, Version, id, ticket, StartRequestAtAStation(ticket, ticketKey, "DE*GEF*E1*2"), EVSE: OtherUId);

            Assert.Multiple(() => {
                Assert.That(again    ["data"]?.Value<String>("authorization_reference"),  Is.EqualTo(authRef), "the same question, another answer");
                Assert.That(onceMore ["data"]?.Value<String>("authorization_reference"),  Is.EqualTo(authRef), "the holder tried again at the same EVSE");
                Assert.That(elsewhere["data"]?.Value<String>("allowed"),                  Is.EqualTo("NOT_ALLOWED"), "one ticket, two EVSEs");
                Assert.That(EMSP.TicketStarts.All.Count,                                  Is.EqualTo(1));
            });

            var online                   = await alice.PostAsync($"/api/v1/tickets/{id}/start", JSONBody(
                                                                     new JProperty("ticket",   Convert.ToBase64String(ticket)),
                                                                     new JProperty("request",  Convert.ToBase64String(StartRequest(ticket, ticketKey, EVSEId)))
                                                                 ));

            Assert.That(online.StatusCode, Is.EqualTo(HttpStatusCode.Conflict), "started at a station, and through this EMSP as well");
            Assert.That(cpo.Commands,      Is.Empty);

            Assert.That((await StartOf(alice, id)).Value<String>("state"), Is.EqualTo("authorized"));

            await PushSession(partner, Version, "S1", id.ToLowerInvariant(), authRef!);

            var asCharging               = await StartOf(alice, id);
            var sameWhileCharging        = await ShownAt(partner, Version, id, ticket, signedAgain);
            var newWhileCharging         = await ShownAt(partner, Version, id, ticket, StartRequestAtAStation(ticket, ticketKey, EVSEId));

            Assert.Multiple(() => {
                Assert.That(asCharging["session"]?.Value<String>("id"),                   Is.EqualTo("S1"));
                Assert.That(sameWhileCharging["data"]?.Value<String>("allowed"),          Is.EqualTo("ALLOWED"));
                Assert.That(newWhileCharging ["data"]?.Value<String>("allowed"),          Is.EqualTo("NOT_ALLOWED"), "a second charge while the first runs");
            });

            var stopped                  = await alice.PostAsync($"/api/v1/tickets/{id}/stop", JSONBody(
                                                                     new JProperty("ticket",   Convert.ToBase64String(ticket)),
                                                                     new JProperty("start",    Convert.ToBase64String(signedAgain)),
                                                                     new JProperty("request",  Convert.ToBase64String(StopRequest(ticket, ticketKey, signedAgain)))
                                                                 ));

            Assert.That(stopped.StatusCode, Is.EqualTo(HttpStatusCode.OK), await stopped.Content.ReadAsStringAsync());

            var afterwards               = await ShownAt(partner, Version, id, ticket, signedAgain);

            Assert.Multiple(() => {
                Assert.That(cpo.Commands.Single(command => command.Name == "STOP_SESSION").JSON.Value<String>("session_id"),  Is.EqualTo("S1"));
                Assert.That(afterwards["data"]?.Value<String>("allowed"),                                                     Is.EqualTo("NOT_ALLOWED"), "a ticket started again after its stop");
            });

        }

        #endregion

        #region AChargeThatIsOverIsNotAllowedAgain()

        /// <summary>
        /// The charge detail record is there: the same start request, allowed
        /// before, is not allowed again - also before the EMSP looked through
        /// its starts and wrote down that this one is over.
        /// </summary>
        [Test]
        public async Task AChargeThatIsOverIsNotAllowedAgain()
        {

            await using var cpo          = await StubCPO.Start("2.2.1");
            using var partner            = await PeeredWith(cpo, "2.2.1");

            using var alice              = await SignedUp("alice");
            var (ticketKey, ticket, id)  = await IssuedTicket(alice);
            using var _                  = ticketKey;

            var start                    = StartRequestAtAStation(ticket, ticketKey, EVSEId);
            var allowed                  = await ShownAt(partner, "2.2.1", id, ticket, start);

            Assert.That(allowed["data"]?.Value<String>("allowed"), Is.EqualTo("ALLOWED"), allowed.ToString());

            await PostCDR(partner, "2.2.1", "CDR-1", "S-1", id.ToLowerInvariant(), allowed["data"]!.Value<String>("authorization_reference")!);

            var again                    = await ShownAt(partner, "2.2.1", id, ticket, start);

            Assert.Multiple(() => {
                Assert.That(again["data"]?.Value<String>("allowed"),                            Is.EqualTo("NOT_ALLOWED"), again.ToString());
                Assert.That(EMSP.IssuedTickets.TryGet(id, out var used) && !used.IsRevoked,     Is.True, "one charge taken for a double use");
            });

        }

        #endregion

        #region ATicketShownAtAStationIsRefused(How, Expected)

        /// <summary>
        /// What was shown has to be this EMSP's ticket, and a start request of
        /// version 2 its holder signed for the EVSE of the CPO that asks.
        /// Nothing refused is written down: the ticket stays unused.
        /// </summary>
        [TestCase("the id alone",                       "NOT_ALLOWED")]
        [TestCase("no start request",                   "NOT_ALLOWED")]
        [TestCase("no Base64",                          "NOT_ALLOWED")]
        [TestCase("nothing of where",                   "NOT_ALLOWED")]
        [TestCase("another EVSE than signed for",       "NOT_ALLOWED")]
        [TestCase("an EVSE nobody has",                 "NOT_ALLOWED")]
        [TestCase("a start request of version 1",       "NOT_ALLOWED")]
        [TestCase("a start request of another key",     "NOT_ALLOWED")]
        [TestCase("a start request of another ticket",  "NOT_ALLOWED")]
        [TestCase("another ticket than its id",         "NOT_ALLOWED")]
        [TestCase("a ticket changed",                   "NOT_ALLOWED")]
        [TestCase("a ticket for DC",                    "NOT_ALLOWED")]
        [TestCase("a ticket taken back",                "BLOCKED")]
        [TestCase("in the name of another CPO",         "NOT_ALLOWED")]
        public async Task ATicketShownAtAStationIsRefused(String How, String Expected)
        {

            await using var cpo          = await StubCPO.Start("2.2.1");
            using var partner            = await PeeredWith(cpo, "2.2.1");

            using var alice              = await SignedUp("alice");
            var (ticketKey, ticket, id)  = await IssuedTicket(alice, How == "a ticket for DC"
                                                                         ? new TicketConditions(Current: TicketCurrent.DC)
                                                                         : null);
            var (otherKey, other, _)     = await IssuedTicket(alice);
            using var __                 = ticketKey;
            using var ___                = otherKey;

            if (How == "a ticket taken back")
                Assert.That((await EMSP.RevokeTicketAsync(id, "alice")).Success, Is.True);

            if (How == "in the name of another CPO")
            {
                partner.DefaultRequestHeaders.Remove("OCPI-from-party-id");
                partner.DefaultRequestHeaders.Add   ("OCPI-from-party-id", "XYZ");
            }

            var start                    = How switch {
                                               "an EVSE nobody has"                 => StartRequestAtAStation(ticket, ticketKey, "DE*GEF*E9*9"),
                                               "another EVSE than signed for"       => StartRequestAtAStation(ticket, ticketKey, "DE*GEF*E1*2"),
                                               "a start request of version 1"       => StartRequest          (ticket, ticketKey, EVSEId),
                                               "a start request of another key"     => StartRequestAtAStation(ticket, otherKey,  EVSEId),
                                               "a start request of another ticket"  => StartRequestAtAStation(other,  ticketKey, EVSEId),
                                               _                                    => StartRequestAtAStation(ticket, ticketKey, EVSEId)
                                           };

            var shown                    = How switch {
                                               "another ticket than its id"         => other,
                                               "a ticket changed"                   => [.. ticket[..^1], (Byte) (ticket[^1] ^ 1)],
                                               _                                    => ticket
                                           };

            var beside                   = new JObject(
                                               new JProperty("location_id",      Location),
                                               new JProperty("evse_uids",        new JArray(EVSEUId)),
                                               new JProperty("charging_ticket",  Convert.ToBase64String(shown)),
                                               new JProperty("start_request",    Convert.ToBase64String(start))
                                           );

            if (How is "the id alone")                         beside.Remove("charging_ticket");
            if (How is "the id alone" or "no start request")   beside.Remove("start_request");
            if (How is "no Base64")                            beside["charging_ticket"] = "%%%";

            var answer                   = await AskedFor(partner, "2.2.1", id, How == "nothing of where" ? null : beside);

            Assert.Multiple(() => {
                Assert.That(answer["data"]?.Value<String>("allowed"),                  Is.EqualTo(Expected), answer.ToString());
                Assert.That(answer["data"]?.Value<String>("authorization_reference"),  Is.Null);
                Assert.That(answer["data"]?["info"]?.Value<String>("text"),            Is.Not.Null.And.Not.Empty, "the CPO is not told why");
                Assert.That(EMSP.TicketStarts.All,                                     Is.Empty, "a ticket refused counts as used");
            });

        }

        #endregion

        #region ATokenThatIsNoTicketStaysUnknown(Token, Type)

        /// <summary>
        /// The id of no ticket of this EMSP, the first characters of one - the
        /// UID of a card may look like them -, and a ticket asked about as a
        /// card: unknown, as every token this EMSP does not know.
        /// </summary>
        [TestCase("nobody's",    "APP_USER")]
        [TestCase("shortened",   "APP_USER")]
        [TestCase("as a card",   "RFID")]
        public async Task ATokenThatIsNoTicketStaysUnknown(String Token, String Type)
        {

            await using var cpo          = await StubCPO.Start("2.2.1");
            using var partner            = await PeeredWith(cpo, "2.2.1");

            using var alice              = await SignedUp("alice");
            var (ticketKey, ticket, id)  = await IssuedTicket(alice);
            using var _                  = ticketKey;

            var uid                      = Token switch {
                                               "nobody's"   => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),
                                               "shortened"  => id[..20],
                                               _            => id
                                           };

            var answer                   = await ShownAt(partner, "2.2.1", uid, ticket, StartRequestAtAStation(ticket, ticketKey, EVSEId), Type: Type);

            Assert.That(answer.Value<Int32>("status_code"), Is.EqualTo(2004), answer.ToString());

        }

        #endregion

        #region ATicketUsedBeforeIsNotStartedOnAtAStation(How)

        /// <summary>
        /// One ticket, one charge: not at a station where it was started on
        /// through this EMSP, or at a station offline whose CPO sent the charge
        /// detail record.
        /// </summary>
        [TestCase("through this EMSP")]
        [TestCase("at a station offline")]
        public async Task ATicketUsedBeforeIsNotStartedOnAtAStation(String How)
        {

            await using var cpo          = await StubCPO.Start("2.2.1");
            using var partner            = await PeeredWith(cpo, "2.2.1");

            using var alice              = await SignedUp("alice");
            var (ticketKey, ticket, id)  = await IssuedTicket(alice);
            using var _                  = ticketKey;

            if (How == "through this EMSP")
                Assert.That((await alice.PostAsync($"/api/v1/tickets/{id}/start", JSONBody(
                                                       new JProperty("ticket",   Convert.ToBase64String(ticket)),
                                                       new JProperty("request",  Convert.ToBase64String(StartRequest(ticket, ticketKey, EVSEId)))
                                                   ))).StatusCode, Is.EqualTo(HttpStatusCode.OK));
            else
                await PostCDR(partner, "2.2.1", "CDR-1", "S-1", id.ToLowerInvariant(), "R-1");

            var answer                   = await ShownAt(partner, "2.2.1", id, ticket, StartRequestAtAStation(ticket, ticketKey, EVSEId));

            Assert.That(answer["data"]?.Value<String>("allowed"), Is.EqualTo("NOT_ALLOWED"), answer.ToString());

        }

        #endregion

        #region TheTicketOfASuspendedAccountIsRefusedWithoutSayingWhy()

        /// <summary>
        /// A ticket of an account that was suspended charges nowhere, and the
        /// CPO does not learn what is between this EMSP and its driver.
        /// </summary>
        [Test]
        public async Task TheTicketOfASuspendedAccountIsRefusedWithoutSayingWhy()
        {

            await using var cpo          = await StubCPO.Start("2.2.1");
            using var partner            = await PeeredWith(cpo, "2.2.1");
            using var admin              = await SignedIn();

            using var alice              = await SignedUp("alice");
            var (ticketKey, ticket, id)  = await IssuedTicket(alice);
            using var _                  = ticketKey;

            var suspended                = await admin.PostAsync("/api/v1/drivers/alice/suspend", JSONBody(new JProperty("reason", "unpaid bills")));

            Assert.That(suspended.IsSuccessStatusCode, Is.True, await suspended.Content.ReadAsStringAsync());

            var answer                   = await ShownAt(partner, "2.2.1", id, ticket, StartRequestAtAStation(ticket, ticketKey, EVSEId));

            Assert.Multiple(() => {
                Assert.That(answer["data"]?.Value<String>("allowed"),  Is.EqualTo("BLOCKED"), answer.ToString());
                Assert.That(answer.ToString(),                         Does.Not.Contain("unpaid").And.Not.Contain("alice"));
            });

        }

        #endregion


        #region (private static) StartRequestAtAStation(Ticket, TicketKey, EVSE)

        /// <summary>
        /// A start request of version 2, as a phone makes one for a station:
        /// with its challenge - and, as the phone's clock is not asked, of an
        /// hour ago.
        /// </summary>
        private static Byte[] StartRequestAtAStation(Byte[]  Ticket,
                                                     ECDsa   TicketKey,
                                                     String  EVSE)

            => Signed(TicketKey, TicketRequest.StartContentType, [
                   new ("typ",        TicketRequest.StartType),
                   new ("v",          TicketRequest.OfflineVersion),
                   new ("ticket",     SHA256.HashData(Ticket)),
                   new ("evse",       EVSE),
                   new ("at",         DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds()),
                   new ("nonce",      RandomNumberGenerator.GetBytes(16)),
                   new ("challenge",  RandomNumberGenerator.GetBytes(TicketRequest.ChallengeLength))
               ]);

        #endregion

        #region (private static) ShownAt(Partner, Version, Token, Ticket, Start, ...) / AskedFor(Partner, Version, Token, Body, Type)

        /// <summary>
        /// The CPO asking whether a charge may start on what was shown at its
        /// station, and this EMSP's answer.
        /// </summary>
        private static Task<JObject> ShownAt(HttpClient  Partner,
                                             String      Version,
                                             String      Token,
                                             Byte[]      Ticket,
                                             Byte[]      Start,
                                             String      EVSE   = EVSEUId,
                                             String      Type   = "APP_USER")

            => AskedFor(Partner,
                        Version,
                        Token,
                        new JObject(
                            new JProperty("location_id",      Location),
                            new JProperty("evse_uids",        new JArray(EVSE)),
                            new JProperty("charging_ticket",  Convert.ToBase64String(Ticket)),
                            new JProperty("start_request",    Convert.ToBase64String(Start))
                        ),
                        Type);

        private static async Task<JObject> AskedFor(HttpClient  Partner,
                                                    String      Version,
                                                    String      Token,
                                                    JObject?    Body,
                                                    String      Type   = "APP_USER")
        {

            var answer = await Partner.PostAsync($"/ext/v{Version}/emsp/tokens/{Token}/authorize?type={Type}",
                                                 Body is null
                                                     ? null
                                                     : new StringContent(Body.ToString(), Encoding.UTF8, "application/json"));

            return JObject.Parse(await answer.Content.ReadAsStringAsync());

        }

        #endregion

    }

}
