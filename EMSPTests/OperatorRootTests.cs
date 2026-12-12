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
using System.Security.Cryptography.X509Certificates;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using NUnit.Framework;

using cloud.charging.open.EMSP.Tickets;

#endregion

namespace cloud.charging.open.EMSP.Tests
{

    /// <summary>
    /// The roots of the charge point operators this EMSP knows, by which an
    /// app proves a station's challenge offline (whitepaper ChargingTickets,
    /// sections 10.2, 10.5 and 13): told by whoever manages the roaming
    /// partners, handed out to the apps of the accounts and to nobody else.
    /// </summary>
    [TestFixture]
    public class OperatorRootTests : AEMSPTests
    {

        #region AnAppGetsTheRootsOfTheCPOs()

        /// <summary>
        /// A root told for a CPO: a driver's app gets it by its CPO, its kid
        /// the SHA-256 of the certificate as the issuers' kids are, and the
        /// certificate itself - and it is still there after a start.
        /// </summary>
        [Test]
        public async Task AnAppGetsTheRootsOfTheCPOs()
        {

            var root           = Root("GEF Station Root", Authority: true, Days: 3650);

            using var admin    = await SignedIn();
            var added          = await admin.PostAsync("/api/v1/tickets/operators", JSONBody(new JProperty("cpo", "DE*GEF"), new JProperty("pem", root.ExportCertificatePem())));

            using var alice    = await SignedUp("alice");
            var answer         = await alice.GetAsync("/api/v1/tickets/operators");
            var body           = JsonConvert.DeserializeObject<JObject>(await answer.Content.ReadAsStringAsync(), new JsonSerializerSettings { DateParseHandling = DateParseHandling.None })!;
            var operators      = body["operators"] as JArray;
            var roots          = operators?[0]?["roots"] as JArray;

            Assert.Multiple(() => {
                Assert.That(added.StatusCode,                           Is.EqualTo(HttpStatusCode.Created));
                Assert.That(answer.StatusCode,                          Is.EqualTo(HttpStatusCode.OK), body.ToString());
                Assert.That(operators,                                  Has.Count.EqualTo(1));
                Assert.That(operators![0].Value<String>("cpo"),         Is.EqualTo("DE*GEF"));
                Assert.That(roots,                                      Has.Count.EqualTo(1));
                Assert.That(roots![0].Value<String>("kid"),             Is.EqualTo(Convert.ToHexString(SHA256.HashData(root.RawData))));
                Assert.That(DateTimeOffset.Parse(roots[0].Value<String>("notAfter")!, System.Globalization.CultureInfo.InvariantCulture).UtcDateTime,
                                                                        Is.EqualTo(root.NotAfter.ToUniversalTime()).Within(TimeSpan.FromSeconds(1)));
                Assert.That(X509Certificate2.CreateFromPem(roots[0].Value<String>("pem")!).RawData,
                                                                        Is.EqualTo(root.RawData));
                Assert.That(body["over"],                               Is.Null, "a driver is told the roots that are over");
                Assert.That(new OperatorRootRegistry(EMSP.OperatorRoots.Directory).All,
                                                                        Has.Count.EqualTo(1), "the root is not written down");
            });

        }

        #endregion

        #region TheRootsAreToldToTheAccountsAlone()

        /// <summary>
        /// The roots are public keys, but the list tells with whom this EMSP
        /// peers: nobody who is not signed in gets it, and only whoever
        /// manages the roaming partners tells a root or forgets one.
        /// </summary>
        [Test]
        public async Task TheRootsAreToldToTheAccountsAlone()
        {

            var root           = Root("GEF Station Root", Authority: true, Days: 3650);

            using var stranger = Anonymous();
            var asked          = await stranger.GetAsync("/api/v1/tickets/operators");

            using var alice    = await SignedUp("alice");
            var told           = await alice.PostAsync("/api/v1/tickets/operators", JSONBody(new JProperty("cpo", "DE*GEF"), new JProperty("pem", root.ExportCertificatePem())));

            Assert.Multiple(() => {
                Assert.That(asked.StatusCode,                Is.EqualTo(HttpStatusCode.Unauthorized));
                Assert.That(told. StatusCode,                Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That(EMSP.OperatorRoots.All,          Is.Empty);
            });

        }

        #endregion

        #region ARootIsRefusedWhere(What)

        /// <summary>
        /// What is not a root of a CPO is not handed out: a certificate of no
        /// authority, one that is over, a CPO not named as "DE*GEF", two
        /// certificates at once.
        /// </summary>
        [TestCase("no authority")]
        [TestCase("over")]
        [TestCase("no cpo")]
        [TestCase("two certificates")]
        public async Task ARootIsRefusedWhere(String What)
        {

            var root    = Root("GEF Station Root", Authority: What != "no authority", Days: What == "over" ? -1 : 3650);
            var pem     = root.ExportCertificatePem();

            if (What == "two certificates")
                pem += "\n" + Root("Another Root", Authority: true, Days: 3650).ExportCertificatePem();

            using var admin  = await SignedIn();
            var told         = await admin.PostAsync("/api/v1/tickets/operators", JSONBody(new JProperty("cpo", What == "no cpo" ? "GEF" : "DE*GEF"), new JProperty("pem", pem)));

            var message      = await told.Content.ReadAsStringAsync();

            Assert.Multiple(() => {
                Assert.That(told.StatusCode,        Is.EqualTo(HttpStatusCode.BadRequest), message);
                Assert.That(EMSP.OperatorRoots.All, Is.Empty);
            });

        }

        #endregion

        #region ARootToldTwiceIsHeldOnce()

        [Test]
        public async Task ARootToldTwiceIsHeldOnce()
        {

            var pem          = Root("GEF Station Root", Authority: true, Days: 3650).ExportCertificatePem();

            using var admin  = await SignedIn();
            var first        = await admin.PostAsync("/api/v1/tickets/operators", JSONBody(new JProperty("cpo", "DE*GEF"), new JProperty("pem", pem)));
            var second       = await admin.PostAsync("/api/v1/tickets/operators", JSONBody(new JProperty("cpo", "de*gef"), new JProperty("pem", pem)));
            var other        = await admin.PostAsync("/api/v1/tickets/operators", JSONBody(new JProperty("cpo", "DE*XYZ"), new JProperty("pem", pem)));

            Assert.Multiple(() => {
                Assert.That(first. StatusCode,                                      Is.EqualTo(HttpStatusCode.Created));
                Assert.That(second.StatusCode,                                      Is.EqualTo(HttpStatusCode.OK));
                Assert.That(other. StatusCode,                                      Is.EqualTo(HttpStatusCode.Created), "the same root of another CPO");
                Assert.That(EMSP.OperatorRoots.All.Select(root => root.CPO),        Is.EqualTo(new[] { "DE*GEF", "DE*XYZ" }));
            });

        }

        #endregion

        #region ARootForgottenIsNoLongerHandedOut()

        [Test]
        public async Task ARootForgottenIsNoLongerHandedOut()
        {

            var root         = Root("GEF Station Root", Authority: true, Days: 3650);
            var kid          = Convert.ToHexString(SHA256.HashData(root.RawData));

            using var admin  = await SignedIn();
            await admin.PostAsync("/api/v1/tickets/operators", JSONBody(new JProperty("cpo", "DE*GEF"), new JProperty("pem", root.ExportCertificatePem())));

            using var alice  = await SignedUp("alice");
            var refused      = await alice.DeleteAsync($"/api/v1/tickets/operators/DE*GEF/roots/{kid}");
            var removed      = await admin.DeleteAsync($"/api/v1/tickets/operators/DE*GEF/roots/{kid}");
            var again        = await admin.DeleteAsync($"/api/v1/tickets/operators/DE*GEF/roots/{kid}");
            var body         = JObject.Parse(await alice.GetStringAsync("/api/v1/tickets/operators"));

            Assert.Multiple(() => {
                Assert.That(refused.StatusCode,                 Is.EqualTo(HttpStatusCode.Forbidden));
                Assert.That(removed.StatusCode,                 Is.EqualTo(HttpStatusCode.OK));
                Assert.That(again.  StatusCode,                 Is.EqualTo(HttpStatusCode.NotFound));
                Assert.That(body["operators"] as JArray,        Is.Empty);
            });

        }

        #endregion

        #region ARootThatIsOverIsNoLongerHandedOut()

        /// <summary>
        /// A root is believed until its notAfter, and not after: an app no
        /// longer gets it, whoever manages the partners sees it as over.
        /// </summary>
        [Test]
        public async Task ARootThatIsOverIsNoLongerHandedOut()
        {

            var root  = Root("GEF Station Root", Authority: true, Days: 3650);

            Assert.That(OperatorRoot.TryRead("DE*GEF", root.ExportCertificatePem(), DateTimeOffset.UtcNow, "test", out var read, out var error), Is.True, error);
            Assert.That(EMSP.OperatorRoots.TryAdd(read! with { NotAfter = DateTimeOffset.UtcNow.AddMinutes(-1) }, out _, out error), Is.True, error);

            using var alice  = await SignedUp("alice");
            using var admin  = await SignedIn();

            var ofAlice      = JObject.Parse(await alice.GetStringAsync("/api/v1/tickets/operators"));
            var ofTheAdmin   = JObject.Parse(await admin.GetStringAsync("/api/v1/tickets/operators"));

            Assert.Multiple(() => {
                Assert.That(ofAlice   ["operators"] as JArray,                      Is.Empty);
                Assert.That(ofTheAdmin["operators"] as JArray,                      Is.Empty);
                Assert.That(ofTheAdmin["over"]?[0]?.Value<String>("cpo"),           Is.EqualTo("DE*GEF"));
            });

        }

        #endregion


        #region TheRootsGoWithTheirCPO()

        /// <summary>
        /// The apps are given the roots of the CPOs this EMSP peers with: a
        /// CPO removed as a roaming partner takes its roots with it, and the
        /// removal says so; another CPO's roots stay.
        /// </summary>
        [Test]
        public async Task TheRootsGoWithTheirCPO()
        {

            using var admin  = await SignedIn();

            var gef          = await Partner(admin, "2.2.1", "GEF");
            await Partner(admin, "2.2.1", "XYZ");

            foreach (var cpo in new[] { "DE*GEF", "DE*XYZ" })
                Assert.That((await admin.PostAsync("/api/v1/tickets/operators",
                                                   JSONBody(new JProperty("cpo", cpo), new JProperty("pem", Root($"{cpo} Root", Authority: true, Days: 3650).ExportCertificatePem())))).StatusCode,
                            Is.EqualTo(HttpStatusCode.Created));

            var removed      = await admin.DeleteAsync($"/api/v1/ocpi/partners/2.2.1/{gef}");
            var said         = JObject.Parse(await removed.Content.ReadAsStringAsync());

            using var alice  = await SignedUp("alice");
            var operators    = JObject.Parse(await alice.GetStringAsync("/api/v1/tickets/operators"))["operators"] as JArray;

            Assert.Multiple(() => {
                Assert.That(removed.StatusCode,                                        Is.EqualTo(HttpStatusCode.OK));
                Assert.That(said.Value<String>("message"),                             Does.Contain("1 root(s) are no longer handed out"));
                Assert.That(said["partners"] as JArray,                                Has.Count.EqualTo(1));
                Assert.That(operators!.Select(entry => entry.Value<String>("cpo")),    Is.EqualTo(new[] { "DE*XYZ" }));
                Assert.That(new OperatorRootRegistry(EMSP.OperatorRoots.Directory).All.Select(root => root.CPO),
                                                                                       Is.EqualTo(new[] { "DE*XYZ" }), "the roots are forgotten, but not on disk");
            });

        }

        #endregion


        #region (private static) Partner(HTTP, Version, PartyId)

        /// <summary>A CPO added as a roaming partner, as the web interface adds one: its id.</summary>
        private static async Task<String> Partner(HttpClient  HTTP,
                                                  String      Version,
                                                  String      PartyId)
        {

            var response  = await HTTP.PostAsync("/api/v1/ocpi/partners", JSONBody(
                                                                              new JProperty("version",      Version),
                                                                              new JProperty("countryCode",  "DE"),
                                                                              new JProperty("partyId",      PartyId),
                                                                              new JProperty("role",         "CPO"),
                                                                              new JProperty("name",         $"CPO {PartyId}")
                                                                          ));
            var text      = await response.Content.ReadAsStringAsync();

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created), text);

            return JObject.Parse(text).Value<String>("id")!;

        }

        #endregion

        #region (private static) Root(Subject, Authority, Days)

        /// <summary>A certificate of P-256, self-signed, of an authority or not.</summary>
        private static X509Certificate2 Root(String   Subject,
                                             Boolean  Authority,
                                             Int32    Days)
        {

            using var key  = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request    = new CertificateRequest($"CN={Subject}, O=GEF, C=DE", key, HashAlgorithmName.SHA256);

            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(Authority, false, 0, true));

            var notBefore  = DateTimeOffset.UtcNow.AddDays(Math.Min(Days, 0) - 1);

            return request.CreateSelfSigned(notBefore, DateTimeOffset.UtcNow.AddDays(Days));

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
