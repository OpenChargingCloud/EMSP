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
using cloud.charging.open.EMSP.Tickets;

#endregion

namespace cloud.charging.open.EMSP.Tests
{

    /// <summary>
    /// The conditions an EMSP asks of every ticket, and of one driver's: a
    /// request that does not name them, or names more than they allow, is
    /// refused, and nothing is added to what the driver signed. A request of
    /// version 1 refused where the file says so. And the contracts section
    /// that says so, read and written.
    /// </summary>
    public class TicketConditionTests : AEMSPTests
    {

        #region Configuration

        protected override JObject Configuration
        {
            get
            {
                var configuration = TestEMSPs.Offline;
                configuration["contracts"]  = new JObject(
                                                  new JProperty("acceptTicketsV1",   false),
                                                  new JProperty("ticketConditions",  new JObject(
                                                                                         new JProperty("countries", new JArray("DE", "AT"))
                                                                                     ))
                                              );
                return TestEMSPs.AcceptingES256(configuration);
            }
        }

        #endregion


        #region TheConditionsAskedAreNamedOrTheTicketIsRefused()

        /// <summary>
        /// This EMSP asks for DE or AT: a ticket that names no country, or
        /// France beside Germany, is refused; one of Germany is signed, its
        /// conditions kept. The operator asks alice for DC on top: a ticket of
        /// Germany alone is refused then, one of DC in Germany signed - and
        /// what this EMSP asks of her is shown, hers and its own.
        /// </summary>
        [Test]
        public async Task TheConditionsAskedAreNamedOrTheTicketIsRefused()
        {

            using var alice        = await SignedUp("alice");
            using var root         = await SignedIn();

            var (account, id, _)   = await TicketTests.AccountKey(alice);

            async Task<HttpResponseMessage> Ask(TicketConditions? Conditions)
            {
                using var key  = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                var ticket     = TicketTests.Ticket(key) with { Conditions = Conditions };
                return await alice.PostAsync("/api/v1/tickets",
                                             JSONBody(new JProperty("request", Convert.ToBase64String(TicketTests.Request(ticket, key, account, Convert.FromHexString(id))))));
            }

            var noCountry          = await Ask(null);
            var beyond             = await Ask(new TicketConditions(Countries: [ "DE", "FR" ]));
            var germany            = await Ask(new TicketConditions(Countries: [ "DE" ]));

            var forDC              = await root.PostAsync("/api/v1/drivers/alice/conditions", JSONBody(new JProperty("current", "DC"), new JProperty("countries", JValue.CreateNull())));
            var unknown            = await root.PostAsync("/api/v1/drivers/alice/conditions", JSONBody(new JProperty("colour",  "green")));
            var germanyAlone       = await Ask(new TicketConditions(Countries: [ "DE" ]));
            var dcInGermany        = await Ask(new TicketConditions(TicketCurrent.DC, [ "DE" ]));

            var tickets            = await GetJSON(alice, "/api/v1/tickets");
            var drivers            = await GetJSON(root,  "/api/v1/drivers");
            var driver             = drivers["drivers"]!.OfType<JObject>().Single(one => one.Value<String>("id") == "alice");

            Assert.Multiple(async () => {

                Assert.That(noCountry.   StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "a ticket that names no country was signed");
                Assert.That(await noCountry.Content.ReadAsStringAsync(), Does.Contain("DE, AT"));
                Assert.That(beyond.      StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "a ticket of France was signed");
                Assert.That(germany.     StatusCode, Is.EqualTo(HttpStatusCode.Created),    await germany.Content.ReadAsStringAsync());

                Assert.That(forDC.       StatusCode, Is.EqualTo(HttpStatusCode.OK),         await forDC.Content.ReadAsStringAsync());
                Assert.That(unknown.     StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "a condition nobody knows was taken");
                Assert.That(germanyAlone.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), "a ticket without DC was signed for an account asked for DC");
                Assert.That(dcInGermany. StatusCode, Is.EqualTo(HttpStatusCode.Created),    await dcInGermany.Content.ReadAsStringAsync());

                Assert.That(EMSP.IssuedTickets.All,                                        Has.Count.EqualTo(2));
                Assert.That(EMSP.IssuedTickets.All.All(one => one.Conditions is not null), Is.True, "the conditions were not kept");
                Assert.That(tickets["tickets"]?.Count(),                                   Is.EqualTo(2));

                Assert.That(drivers["conditions"]?["countries"]?.Values<String>(),        Is.EqualTo(new[] { "DE", "AT" }));
                Assert.That(driver["ownConditions"]?.Value<String>("current"),             Is.EqualTo("DC"));
                Assert.That(driver["ownConditions"]?["countries"],                         Is.Null, "a condition left to this EMSP was the account's own");
                Assert.That(driver["conditions"]?.Value<String>("current"),                Is.EqualTo("DC"));
                Assert.That(driver["conditions"]?["countries"]?.Values<String>(),          Is.EqualTo(new[] { "DE", "AT" }));

            });

        }

        #endregion

        #region AVersionOneRequestIsRefusedWhereTheFileSaysSo()

        [Test]
        public async Task AVersionOneRequestIsRefusedWhereTheFileSaysSo()
        {

            using var alice        = await SignedUp("alice");
            var (account, id, _)   = await TicketTests.AccountKey(alice);
            using var key          = ECDsa.Create(ECCurve.NamedCurves.nistP256);

            var ticket             = TicketTests.Ticket(key) with { Version = ChargingTicket.FirstVersion };
            var answer             = await alice.PostAsync("/api/v1/tickets",
                                                           JSONBody(new JProperty("request", Convert.ToBase64String(TicketTests.Request(ticket, key, account, Convert.FromHexString(id))))));

            Assert.Multiple(async () => {
                Assert.That(EMSP.AcceptTicketsV1,     Is.False);
                Assert.That(answer.StatusCode,        Is.EqualTo(HttpStatusCode.BadRequest), await answer.Content.ReadAsStringAsync());
                Assert.That(EMSP.IssuedTickets.All,   Is.Empty);
            });

        }

        #endregion

        #region TheContractsSectionSaysWhatItMeans(JSON)

        [TestCase("""{ "acceptTicketsV1": "no" }""")]
        [TestCase("""{ "ticketConditions": 5 }""")]
        [TestCase("""{ "ticketConditions": { "colour": "green" } }""")]
        [TestCase("""{ "ticketConditions": { "current": "AD" } }""")]
        [TestCase("""{ "ticketConditions": { "countries": [ ] } }""")]
        [TestCase("""{ "ticketConditions": { "countries": [ "DEU" ] } }""")]
        [TestCase("""{ "ticketConditions": { "countries": [ "DE", "DE" ] } }""")]
        [TestCase("""{ "ticketConditions": { "cpos": [ "GEF" ] } }""")]
        public void AContractsSectionThatSaysNothingSensibleIsRefused(String JSON)
        {
            Assert.That(ContractsConfiguration.TryParse(JObject.Parse(JSON), out _, out var error), Is.False, JSON);
            Assert.That(error, Is.Not.Null.And.Contains("contracts"));
        }

        [Test]
        public void AContractsSectionWithConditionsIsWrittenAsItWasRead()
        {

            var json = JObject.Parse("""{ "acceptTicketsV1": false, "ticketConditions": { "current": "AC", "countries": [ "DE", "AT" ], "cpos": [ "DE*GEF" ], "evses": [ "DE*GEF*E2*1" ] } }""");

            Assert.That(ContractsConfiguration.TryParse(json, out var configuration, out var error), Is.True, error);
            Assert.That(JToken.DeepEquals(configuration!.ToJSON(), json), Is.True, configuration.ToJSON().ToString());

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

    }

}
