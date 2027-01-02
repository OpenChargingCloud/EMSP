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
using System.Net.Http.Json;

using Newtonsoft.Json.Linq;

using NUnit.Framework;

using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Security;

using org.GraphDefined.Vanaheimr.Illias;

using cloud.charging.open.EMSP.Tickets;
using org.GraphDefined.Vanaheimr.COSE;
using org.GraphDefined.Vanaheimr.MetrologicalCBOR;

using EMSPClass = cloud.charging.open.EMSP.EMSP;

#endregion

namespace cloud.charging.open.EMSP.Tests
{

    /// <summary>
    /// The sign-in with an account key: a challenge, its signed answer, and
    /// a session as the password gives one - and every answer it refuses.
    /// </summary>
    [TestFixture]
    public class KeyLoginTests : AEMSPTests
    {

        #region AnAccountKeySignsIn()

        /// <summary>
        /// A browser that knows no password signs in with a composite
        /// account key, and is the account from then on: the two cookies of
        /// a session, the account as /ext/auth/me has it.
        /// </summary>
        [Test]
        public async Task AnAccountKeySignsIn()
        {

            using var alice      = await SignedUp("alice");
            var (key, id, _)     = await TicketCompositeTests.CompositeAccountKey(alice, "Phone");

            using var browser    = Anonymous();
            var answer           = await Login(browser, key, id);
            var body             = JObject.Parse(await answer.Content.ReadAsStringAsync());

            Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.OK), body.ToString());

            var keys             = await browser.GetAsync("/api/v1/account-keys");
            var listed           = JObject.Parse(await keys.Content.ReadAsStringAsync());

            Assert.Multiple(() => {
                Assert.That(answer.Headers.TryGetValues("Set-Cookie", out var cookies),   Is.True, "no cookies");
                Assert.That(cookies,                                                       Has.Some.Contains("HttpOnly"), "no session cookie");
                Assert.That(body.ToString(),                                               Does.Contain("alice"));
                Assert.That(keys.StatusCode,                                               Is.EqualTo(HttpStatusCode.OK), listed.ToString());
                Assert.That(listed["certificates"]?[0]?.Value<String>("id"),               Is.EqualTo(id), "signed in as somebody else");
            });

        }

        #endregion

        #region AChallengeAnswersOnce()

        [Test]
        public async Task AChallengeAnswersOnce()
        {

            using var alice      = await SignedUp("alice");
            var (key, id, _)     = await TicketCompositeTests.CompositeAccountKey(alice);

            using var browser    = Anonymous();
            var challenge        = await Challenge(browser);

            var first            = await browser.PostAsync("/api/v1/auth/key/login", Body(Signed(key, id, challenge)));
            var second           = await Anonymous().PostAsync("/api/v1/auth/key/login", Body(Signed(key, id, challenge)));

            Assert.Multiple(async () => {
                Assert.That(first. StatusCode,                         Is.EqualTo(HttpStatusCode.OK));
                Assert.That(second.StatusCode,                         Is.EqualTo(HttpStatusCode.Unauthorized));
                Assert.That(await second.Content.ReadAsStringAsync(),  Does.Contain("unknown, used or over"));
            });

        }

        #endregion

        #region ALoginIsRefusedFor(What)

        [TestCase("another key")]
        [TestCase("another EMSP")]
        [TestCase("an unknown certificate")]
        [TestCase("an unknown challenge")]
        [TestCase("a ticket's content type")]
        public async Task ALoginIsRefusedFor(String What)
        {

            using var alice      = await SignedUp("alice");
            var (key, id, _)     = await TicketCompositeTests.CompositeAccountKey(alice);
            var other            = CompositeMLDsaPrivateKeyParameters.Generate(CompositeMLDsaParameters.MLDsa44Ed25519, new SecureRandom());

            using var browser    = Anonymous();
            var challenge        = await Challenge(browser);

            var request          = What switch {
                                       "another key"              => Signed(other, id, challenge),
                                       "another EMSP"             => Signed(key, id, challenge, EMSPParty: "DE*XYZ"),
                                       "an unknown certificate"   => Signed(key, new String('A', 64), challenge),
                                       "an unknown challenge"     => Signed(key, id, new Byte[32]),
                                       _                          => Signed(key, id, challenge, ContentType: ChargingTicket.ContentType)
                                   };

            var answer           = await browser.PostAsync("/api/v1/auth/key/login", Body(request));
            var keys             = await browser.GetAsync("/api/v1/account-keys");

            Assert.Multiple(() => {
                Assert.That(answer.StatusCode,  Is.AnyOf(HttpStatusCode.Unauthorized, HttpStatusCode.BadRequest));
                Assert.That(answer.Headers.Contains("Set-Cookie"), Is.False, "a cookie for a refused sign-in");
                Assert.That(keys.StatusCode,    Is.Not.EqualTo(HttpStatusCode.OK), "signed in after all");
            });

        }

        #endregion

        #region AKeyOfALoginTakenBackEndsItsSession()

        /// <summary>
        /// The sessions an account key opened end when its certificate is
        /// taken back - the session of the password does not.
        /// </summary>
        [Test]
        public async Task AKeyOfALoginTakenBackEndsItsSession()
        {

            using var alice      = await SignedUp("alice");
            var (key, id, _)     = await TicketCompositeTests.CompositeAccountKey(alice);

            using var browser    = Anonymous();
            var login            = await Login(browser, key, id);

            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await browser.GetAsync("/api/v1/account-keys")).StatusCode, Is.EqualTo(HttpStatusCode.OK));

            var revoked          = await alice.PostAsync($"/api/v1/account-keys/{id}/revoke", JSONBody());

            Assert.That(revoked.StatusCode, Is.EqualTo(HttpStatusCode.OK), await revoked.Content.ReadAsStringAsync());

            var after            = await browser.GetAsync("/api/v1/account-keys");
            var stillAlice       = await alice.  GetAsync("/api/v1/account-keys");
            var again            = await Login(Anonymous(), key, id);

            Assert.Multiple(() => {
                Assert.That(after.     StatusCode,  Is.Not.EqualTo(HttpStatusCode.OK), "the key's session outlived its certificate");
                Assert.That(stillAlice.StatusCode,  Is.EqualTo(HttpStatusCode.OK),     "the password's session ended with the key");
                Assert.That(again.     StatusCode,  Is.EqualTo(HttpStatusCode.Unauthorized), "a key taken back signs in");
            });

        }

        #endregion

        #region AChallengeTellsWhatToSign()

        [Test]
        public async Task AChallengeTellsWhatToSign()
        {

            using var browser  = Anonymous();
            var answer         = await browser.PostAsync("/api/v1/auth/key/challenge", JSONBody());
            var body           = JObject.Parse(await answer.Content.ReadAsStringAsync());

            Assert.Multiple(() => {
                Assert.That(answer.StatusCode,                                         Is.EqualTo(HttpStatusCode.OK), body.ToString());
                Assert.That(Convert.FromBase64String(body.Value<String>("challenge")!), Has.Length.EqualTo(32));
                Assert.That(body.Value<String>("emsp"),                                 Is.EqualTo(EMSP.TicketParty));
                Assert.That(body["algorithms"]?.Values<String>(),                       Is.EqualTo(new[] { "ML-DSA-44-Ed25519" }));
                Assert.That(body["expires"]!.ToObject<DateTimeOffset>(),                 Is.EqualTo(DateTimeOffset.UtcNow.AddSeconds(60)).Within(TimeSpan.FromSeconds(10)));
            });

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

        #region (private) Challenge(HTTP) / Login(HTTP, Key, Id)

        private static async Task<Byte[]> Challenge(HttpClient HTTP)
        {

            var answer = await HTTP.PostAsync("/api/v1/auth/key/challenge", JSONBody());

            Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.OK), await answer.Content.ReadAsStringAsync());

            return Convert.FromBase64String(JObject.Parse(await answer.Content.ReadAsStringAsync()).Value<String>("challenge")!);

        }

        private async Task<HttpResponseMessage> Login(HttpClient              HTTP,
                                                      AsymmetricKeyParameter  Key,
                                                      String                  Id)

            => await HTTP.PostAsync("/api/v1/auth/key/login", Body(Signed(Key, Id, await Challenge(HTTP))));

        #endregion

        #region (private) Signed(Key, Id, Challenge, EMSPParty = null, ContentType = null) / Body(Request)

        /// <summary>
        /// The answer to a challenge as a browser signs it: a COSE_Sign of a
        /// KeyLogin, signed by the account key.
        /// </summary>
        private Byte[] Signed(AsymmetricKeyParameter  Key,
                              String                  Id,
                              Byte[]                  Challenge,
                              String?                 EMSPParty    = null,
                              String?                 ContentType  = null)

            => COSESign.Sign(CBORValue.FromMap(new List<KeyValuePair<CBORValue, CBORValue>> {
                                 new ("typ",        EMSPClass.KeyLoginType),
                                 new ("v",          (Int64) EMSPClass.KeyLoginVersion),
                                 new ("emsp",       EMSPParty ?? EMSP.TicketParty),
                                 new ("challenge",  Challenge),
                                 new ("at",         DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                             }).ToByteArray(new CBORWriterOptions { Deterministic = true }),
                             Key,
                             ChargingTicket.SignatureHeader(COSEAlgorithm.MLDsa44Ed25519, Convert.FromHexString(Id)),
                             BodyProtectedHeader: new COSEHeaders((COSEHeaderLabel.ContentType, CBORValue.FromText(ContentType ?? EMSPClass.KeyLoginContentType)))).
                   ToByteArray();

        private static StringContent Body(Byte[] Request)
            => JSONBody(new JProperty("request", Convert.ToBase64String(Request)));

        #endregion

    }

}
