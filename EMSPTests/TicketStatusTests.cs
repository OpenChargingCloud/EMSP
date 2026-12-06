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

using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Security;

using org.GraphDefined.Vanaheimr.Illias;

using cloud.charging.open.EMSP.Configuration;
using cloud.charging.open.EMSP.Tickets;

#endregion

namespace cloud.charging.open.EMSP.Tests
{

    /// <summary>
    /// What a station that decides on a ticket by itself gets from this EMSP:
    /// the ticket issuers, and the status list of the tickets taken back,
    /// signed by the ticket issuer - asked for by anybody, signed anew when a
    /// ticket is taken back, and refused where it is not what it says.
    /// </summary>
    [TestFixture]
    public class TicketStatusTests : AEMSPTests
    {

        #region Data

        private static readonly CompositeMLDsaParameters  composite  = CompositeMLDsaParameters.MLDsa44Ed25519;

        /// <summary>
        /// The fifth test vector of the paper: the status list of DE*GDF,
        /// signed 2027-01-01T00:00:00Z, believed for a day, two tickets taken
        /// back - the ids 00..0F and 0F..00.
        /// </summary>
        private const String  StatusVector        = "A6617601636578701A6B383E00636961741A6B36EC80637479706C5469636B657453746174757364656D73706644452A474446677265766F6B65648250000102030405060708090A0B0C0D0E0F500F0E0D0C0B0A09080706050403020100";
        private const String  StatusVectorSHA256  = "377E93274BEFFAA3656655797EA09B8060D8E8CA42E3668F41BF5BF5F8E507CE";

        #endregion


        #region ATicketTakenBackIsOnTheSignedStatusList()

        /// <summary>
        /// The status list, asked for by somebody who is not signed in: a
        /// COSE_Sign by the ticket issuer the issuers' list names, believed
        /// for a day - and, once a ticket was taken back, signed anew with
        /// that ticket on it, and not the others.
        /// </summary>
        [Test]
        public async Task ATicketTakenBackIsOnTheSignedStatusList()
        {

            using var alice        = await SignedUp("alice");
            var (account, id, _)   = await TicketCompositeTests.CompositeAccountKey(alice);

            var first              = await Ticket(alice, account, id);
            var second             = await Ticket(alice, account, id);

            using var station      = Anonymous();
            var issuers            = await Issuers(station);

            var before             = await Status(station, issuers);

            var revoked            = await alice.PostAsync($"/api/v1/tickets/{first}/revoke", JSONBody());
            Assert.That(revoked.StatusCode, Is.EqualTo(HttpStatusCode.OK), await revoked.Content.ReadAsStringAsync());

            var after              = await Status(station, issuers);

            Assert.Multiple(() => {
                Assert.That(before.Revoked,                         Is.Empty);
                Assert.That(after. EMSP,                            Is.EqualTo(EMSP.TicketParty));
                Assert.That(after. IsRevoked(Convert.FromHexString(first)),   Is.True,  "the ticket taken back is not on it");
                Assert.That(after. IsRevoked(Convert.FromHexString(second)),  Is.False, "a ticket not taken back is on it");
                Assert.That(after. IssuedAt,                        Is.GreaterThan(before.IssuedAt), "not signed anew");
                Assert.That(after. NotAfter - after.IssuedAt,       Is.EqualTo(TimeSpan.FromHours(ContractsConfiguration.DefaultTicketStatusHours)));
            });

        }

        #endregion

        #region TheStatusListIsTheSameUntilATicketIsTakenBack()

        [Test]
        public async Task TheStatusListIsTheSameUntilATicketIsTakenBack()
        {

            using var station  = Anonymous();

            var first          = await station.GetByteArrayAsync("/api/v1/tickets/status");
            var second         = await station.GetByteArrayAsync("/api/v1/tickets/status");

            Assert.That(Convert.ToHexString(second), Is.EqualTo(Convert.ToHexString(first)));

        }

        #endregion

        #region TakingBackAnAccountKeyTakesBackTheTicketsItAskedFor()

        /// <summary>
        /// A phone lost is lost with its account key and its tickets' keys: the
        /// account key taken back takes the tickets it asked for back with it,
        /// and not those another key of the account asked for.
        /// </summary>
        [Test]
        public async Task TakingBackAnAccountKeyTakesBackTheTicketsItAskedFor()
        {

            using var alice           = await SignedUp("alice");
            var (lost,  lostId,  _)   = await TicketCompositeTests.CompositeAccountKey(alice, "Lost phone");
            var (other, otherId, _)   = await TicketCompositeTests.CompositeAccountKey(alice, "Tablet");

            var ofTheLost             = await Ticket(alice, lost,  lostId);
            var ofTheOther            = await Ticket(alice, other, otherId);

            var revoked               = await alice.PostAsync($"/api/v1/account-keys/{lostId}/revoke", JSONBody());
            var message               = await revoked.Content.ReadAsStringAsync();

            Assert.That(revoked.StatusCode, Is.EqualTo(HttpStatusCode.OK), message);

            using var station         = Anonymous();
            var status                = await Status(station, await Issuers(station));

            Assert.Multiple(() => {
                Assert.That(message,                                              Does.Contain("1 ticket(s)"));
                Assert.That(status.IsRevoked(Convert.FromHexString(ofTheLost)),   Is.True,  "a ticket of the key taken back is still good");
                Assert.That(status.IsRevoked(Convert.FromHexString(ofTheOther)),  Is.False, "a ticket of another key was taken back");
            });

        }

        #endregion

        #region TheIssuersAreToldToAnybody()

        [Test]
        public async Task TheIssuersAreToldToAnybody()
        {

            using var station  = Anonymous();
            var answer         = await station.GetAsync("/api/v1/tickets/issuers");
            var body           = JObject.Parse(await answer.Content.ReadAsStringAsync());
            var issuers        = body["issuers"] as JArray;

            Assert.Multiple(() => {
                Assert.That(answer.StatusCode,                                      Is.EqualTo(HttpStatusCode.OK), body.ToString());
                Assert.That(body.Value<String>("emsp"),                             Is.EqualTo(EMSP.TicketParty));
                Assert.That(body.Value<Int32>("statusLifetime"),                    Is.EqualTo(24 * 3600));
                Assert.That(issuers,                                                Has.Count.EqualTo(1));
                Assert.That(issuers![0].Value<String>("algorithm"),                 Is.EqualTo("ML-DSA-44-Ed25519"));
                Assert.That(issuers[0].Value<Boolean>("signs"),                     Is.True);
                Assert.That(issuers[0].Value<String>("kid"),                        Is.EqualTo(Convert.ToHexString(EMSP.TicketIssuer.KeyId)));
                Assert.That(issuers[0].Value<String>("pem"),                        Does.StartWith("-----BEGIN CERTIFICATE-----"));
            });

        }

        #endregion

        #region AStatusListIsRefusedFor(What)

        [TestCase("another payload")]
        [TestCase("another issuer")]
        [TestCase("a ticket's content type")]
        public async Task AStatusListIsRefusedFor(String What)
        {

            using var station  = Anonymous();
            var issuers        = await Issuers(station);
            var signed         = await station.GetByteArrayAsync("/api/v1/tickets/status");
            var stranger       = CompositeMLDsaPrivateKeyParameters.Generate(composite, new SecureRandom());
            var list           = new TicketStatusList("DE*GDF", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1), []);

            var message        = What switch {

                                     "another payload"  => Tampered(signed),

                                     "another issuer"   => COSESign.Sign(list.Encode(),
                                                                         stranger,
                                                                         ChargingTicket.SignatureHeader(COSEAlgorithm.MLDsa44Ed25519, EMSP.TicketIssuer.KeyId),
                                                                         BodyProtectedHeader: new COSEHeaders((COSEHeaderLabel.ContentType, CBORValue.FromText(TicketStatusList.ContentType)))).
                                                               ToByteArray(),

                                     _                  => COSESign.Sign(list.Encode(),
                                                                         EMSP.TicketIssuer.COSEKey,
                                                                         ChargingTicket.SignatureHeader(EMSP.TicketIssuer.Algorithm, EMSP.TicketIssuer.KeyId),
                                                                         BodyProtectedHeader: ChargingTicket.BodyHeader).
                                                               ToByteArray()

                                 };

            Assert.That(TicketStatusList.TryVerify(message, issuers, out _, out var error), Is.False);
            Assert.That(error, Is.Not.Null.And.Not.Empty);

        }

        #endregion

        #region AStatusListPayloadIsRefusedFor(Hex)

        [TestCase("A6617602636578701A6B383E00636961741A6B36EC80637479706C5469636B657453746174757364656D73706644452A474446677265766F6B656480",                              "another version")]
        [TestCase("A6617601636578701A6B36EC80636961741A6B36EC80637479706C5469636B657453746174757364656D73706644452A474446677265766F6B656480",                              "over when it was signed")]
        [TestCase("A6617601636578701A6B383E00636961741A6B36EC80637479706C5469636B657453746174757364656D73706644452A474446677265766F6B6564814F000102030405060708090A0B0C0D0E", "an id of 15 bytes")]
        [TestCase("A6617601636578701A6B383E00636961741A6B36EC80637479706C5469636B657453746174757364656D73706644452A474446677265766F6B65648250000102030405060708090A0B0C0D0E0F50000102030405060708090A0B0C0D0E0F", "an id twice")]
        [TestCase("A6617601636578701A6B383E00636961741A6B36EC80637479706C5469636B657453746174757364656D73706644452A474446677265766F6B656482500F0E0D0C0B0A0908070605040302010050000102030405060708090A0B0C0D0E0F", "ids not sorted")]
        public void AStatusListPayloadIsRefusedFor(String Hex, String What)
        {
            Assert.That(TicketStatusList.TryDecode(Convert.FromHexString(Hex), out _, out var error), Is.False, What);
            Assert.That(error, Is.Not.Null.And.Not.Empty, What);
        }

        #endregion

        #region TheStatusVectorIsWrittenAndRead()

        [Test]
        public void TheStatusVectorIsWrittenAndRead()
        {

            var list = new TicketStatusList("DE*GDF",
                                            new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero),
                                            new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero),
                                            [ Enumerable.Range(0, 16).Select(at => (Byte) (15 - at)).ToArray(),
                                              Enumerable.Range(0, 16).Select(at => (Byte) at).ToArray() ]);

            Assert.Multiple(() => {
                Assert.That(Convert.ToHexString(list.Encode()),                                   Is.EqualTo(StatusVector), "the ids not sorted, or written otherwise");
                Assert.That(Convert.ToHexString(SHA256.HashData(Convert.FromHexString(StatusVector))), Is.EqualTo(StatusVectorSHA256));
                Assert.That(TicketStatusList.TryDecode(Convert.FromHexString(StatusVector), out var read, out var error), Is.True, error);
                Assert.That(read!.Revoked,                                                        Has.Count.EqualTo(2));
                Assert.That(Convert.ToHexString(read.Encode()),                                   Is.EqualTo(StatusVector));
            });

        }

        #endregion

        #region ATicketMayBeginAtTheStartOfTheDay()

        /// <summary>
        /// A ticket that begins at the start of the day, in UTC, as an app
        /// asks for one of the offline profile: signed, though that is more
        /// than five minutes ago - the second it was asked is not in it.
        /// </summary>
        [Test]
        public async Task ATicketMayBeginAtTheStartOfTheDay()
        {

            using var alice       = await SignedUp("alice");
            var (account, id, _)  = await TicketCompositeTests.CompositeAccountKey(alice);

            var startOfDay        = new DateTimeOffset(DateTimeOffset.UtcNow.UtcDateTime.Date, TimeSpan.Zero);
            var ticketKey         = CompositeMLDsaPrivateKeyParameters.Generate(composite, new SecureRandom());
            var ticket            = TicketCompositeTests.Ticket(ticketKey) with { NotBefore = startOfDay, NotAfter = startOfDay.AddDays(1) };
            var request           = TicketCompositeTests.Request(ticket, ticketKey, account, Convert.FromHexString(id));

            var answer            = await alice.PostAsync("/api/v1/tickets", JSONBody(new JProperty("request", Convert.ToBase64String(request))));

            Assert.Multiple(async () => {
                Assert.That(answer.StatusCode,                         Is.EqualTo(HttpStatusCode.Created), await answer.Content.ReadAsStringAsync());
                Assert.That(EMSP.IssuedTickets.All.Single().NotBefore, Is.EqualTo(startOfDay));
                Assert.That(EMSP.EarliestTicketStart(startOfDay.AddMinutes(2)), Is.EqualTo(startOfDay.AddMinutes(-3)), "just after midnight, five minutes back");
            });

        }

        #endregion

        #region TheOfflineProfileIsTheSameForEveryApp()

        /// <summary>
        /// The offline profile an app reads with its tickets: none while no
        /// limit of energy or time applies - a station offline starts on no
        /// ticket without one - and, once the account has limits, those, the
        /// longest a ticket is good for and how many an app holds, beginning
        /// at the start of the day.
        /// </summary>
        [Test]
        public async Task TheOfflineProfileIsTheSameForEveryApp()
        {

            using var root    = await SignedIn();
            using var alice   = await SignedUp("alice");

            var before        = await GetJSON(alice, "/api/v1/tickets");

            var limits        = await root.PostAsync("/api/v1/drivers/alice/limits", JSONBody(new JProperty("maxKWh", 30), new JProperty("maxOpenTickets", 5)));
            Assert.That(limits.StatusCode, Is.EqualTo(HttpStatusCode.OK), await limits.Content.ReadAsStringAsync());

            var after         = await GetJSON(alice, "/api/v1/tickets");
            var offline       = after["offline"] as JObject;

            Assert.Multiple(() => {
                Assert.That(before["offline"]?.Type,                              Is.EqualTo(JTokenType.Null), before.ToString());
                Assert.That(offline,                                              Is.Not.Null,                 after.ToString());
                Assert.That(offline!["limits"]?.Value<Decimal>("maxKWh"),         Is.EqualTo(30m));
                Assert.That(offline["limits"]?["maxMinutes"],                     Is.Null);
                Assert.That(offline.Value<Int32>("validityDays"),                 Is.EqualTo(30));
                Assert.That(offline.Value<Int32>("count"),                        Is.EqualTo(5));
                Assert.That(offline.Value<String>("notBefore"),                   Is.EqualTo("startOfDayUTC"));
            });

        }

        #endregion

        #region TheOfflineProfileIsRead(JSON) / IsRefused(JSON)

        [Test]
        public void TheOfflineProfileIsRead()
        {

            var json = """{ "offlineTickets": { "maxKWh": 20, "maxMinutes": 240, "maxValidityDays": 7, "maxOpenTickets": 3 } }""";

            Assert.That(ContractsConfiguration.TryParse(JObject.Parse(json), out var configuration, out var error), Is.True, error);

            Assert.Multiple(() => {
                Assert.That(configuration!.OfflineTickets,                                                   Is.EqualTo(new Drivers.TicketLimits(null, 20m, 240, 7, 3)));
                Assert.That(ContractsConfiguration.TryParse(configuration.ToJSON(), out var again, out _),    Is.True);
                Assert.That(again!.OfflineTickets,                                                           Is.EqualTo(configuration.OfflineTickets));
            });

        }

        [TestCase("""{ "offlineTickets": { "maxValidityDays": 7 } }""")]
        [TestCase("""{ "offlineTickets": { "maxKWh": -1 } }""")]
        [TestCase("""{ "offlineTickets": 20 }""")]
        public void TheOfflineProfileIsRefused(String JSON)
        {
            Assert.That(ContractsConfiguration.TryParse(JObject.Parse(JSON), out _, out var error), Is.False, JSON);
            Assert.That(error, Does.Contain("offlineTickets"));
        }

        #endregion

        #region TheStatusHoursAreRead(JSON, Hours) / AreRefused(JSON)

        [TestCase("""{ "ticketStatusHours": 1 }""",    1u)]
        [TestCase("""{ "ticketStatusHours": 168 }""",  168u)]
        public void TheStatusHoursAreRead(String JSON, UInt32 Hours)
        {

            Assert.That(ContractsConfiguration.TryParse(JObject.Parse(JSON), out var configuration, out var error), Is.True, error);

            Assert.Multiple(() => {
                Assert.That(configuration!.TicketStatusHours,                                                Is.EqualTo(Hours));
                Assert.That(ContractsConfiguration.TryParse(configuration.ToJSON(), out var again, out _),    Is.True);
                Assert.That(again!.TicketStatusHours,                                                         Is.EqualTo(Hours));
            });

        }

        [TestCase("""{ "ticketStatusHours": 0 }""")]
        [TestCase("""{ "ticketStatusHours": 169 }""")]
        [TestCase("""{ "ticketStatusHours": "a day" }""")]
        public void TheStatusHoursAreRefused(String JSON)
        {
            Assert.That(ContractsConfiguration.TryParse(JObject.Parse(JSON), out _, out var error), Is.False, JSON);
            Assert.That(error, Does.Contain("ticketStatusHours"));
        }

        #endregion


        #region (private) SignedUp(Username)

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

        #endregion

        #region (private static) Ticket(HTTP, AccountKey, AccountKeyId)

        /// <summary>A composite ticket signed for the account: its id.</summary>
        private static async Task<String> Ticket(HttpClient                          HTTP,
                                                 CompositeMLDsaPrivateKeyParameters  AccountKey,
                                                 String                              AccountKeyId)
        {

            var ticketKey  = CompositeMLDsaPrivateKeyParameters.Generate(composite, new SecureRandom());
            var ticket     = TicketCompositeTests.Ticket(ticketKey);
            var request    = TicketCompositeTests.Request(ticket, ticketKey, AccountKey, Convert.FromHexString(AccountKeyId));

            var answer     = await HTTP.PostAsync("/api/v1/tickets", JSONBody(new JProperty("request", Convert.ToBase64String(request))));

            Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.Created), await answer.Content.ReadAsStringAsync());

            return ticket.IdText;

        }

        #endregion

        #region (private static) Issuers(HTTP) / Status(HTTP, Issuers)

        /// <summary>
        /// The ticket issuers as a station takes them: from their
        /// certificates, as the issuers' list names them.
        /// </summary>
        private static async Task<IReadOnlyList<(AsymmetricKeyParameter Key, COSEAlgorithm Algorithm, Byte[] KeyId)>> Issuers(HttpClient HTTP)
        {

            var body    = JObject.Parse(await HTTP.GetStringAsync("/api/v1/tickets/issuers"));
            var result  = new List<(AsymmetricKeyParameter, COSEAlgorithm, Byte[])>();

            foreach (var issuer in body["issuers"]!.Children<JObject>())
            {

                var certificate = TicketCompositeTests.Certificate(issuer.Value<String>("pem")!);

                Assert.That(CompositeMLDsaX509.TryParsePublicKey(certificate.SubjectPublicKeyInfo, out var key), Is.True);
                Assert.That(TicketAlgorithms.TryParse(issuer.Value<String>("algorithm")!, out var algorithm),     Is.True);
                Assert.That(issuer.Value<String>("kid"), Is.EqualTo(Convert.ToHexString(SHA256.HashData(certificate.GetEncoded()))));

                result.Add((key!, algorithm, Convert.FromHexString(issuer.Value<String>("kid")!)));

            }

            return result;

        }

        /// <summary>
        /// The status list as a station takes it: as application/cose, its
        /// signature checked against the issuers.
        /// </summary>
        private static async Task<TicketStatusList> Status(HttpClient                                                                       HTTP,
                                                           IEnumerable<(AsymmetricKeyParameter Key, COSEAlgorithm Algorithm, Byte[] KeyId)>  Issuers)
        {

            var answer = await HTTP.GetAsync("/api/v1/tickets/status");

            Assert.That(answer.StatusCode,                         Is.EqualTo(HttpStatusCode.OK));
            Assert.That(answer.Content.Headers.ContentType?.MediaType, Is.EqualTo("application/cose"));

            Assert.That(TicketStatusList.TryVerify(await answer.Content.ReadAsByteArrayAsync(), Issuers, out var list, out var error), Is.True, error);

            return list!;

        }

        #endregion

        #region (private static) Tampered(Message)

        /// <summary>
        /// The message with its emsp changed to another party of as many bytes.
        /// </summary>
        private static Byte[] Tampered(Byte[] Message)
        {

            var hex = Convert.ToHexString(Message);
            var at  = hex.IndexOf("44452A474446", StringComparison.Ordinal);

            Assert.That(at, Is.GreaterThanOrEqualTo(0));

            return Convert.FromHexString(hex[..at] + "44452A585958" + hex[(at + 12)..]);

        }

        #endregion

    }

}
