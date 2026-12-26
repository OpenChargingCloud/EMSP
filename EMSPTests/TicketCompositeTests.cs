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

using Newtonsoft.Json.Linq;

using NUnit.Framework;

using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;

using org.GraphDefined.Vanaheimr.Illias;

using cloud.charging.open.EMSP.Configuration;
using cloud.charging.open.EMSP.Tickets;
using org.GraphDefined.Vanaheimr.COSE;
using org.GraphDefined.Vanaheimr.MetrologicalCBOR;

#endregion

namespace cloud.charging.open.EMSP.Tests
{

    /// <summary>
    /// The account keys and the charging tickets of ML-DSA-44 and Ed25519 as
    /// one composite [RFC 10073; COSE alg -58]: what an EMSP whose
    /// configuration says nothing of its algorithms accepts, and makes its
    /// own keys of - and the keys on P-256 it refuses then.
    /// </summary>
    [TestFixture]
    public class TicketCompositeTests : AEMSPTests
    {

        #region Data

        private static readonly CompositeMLDsaParameters  composite  = CompositeMLDsaParameters.MLDsa44Ed25519;

        #endregion


        #region TheOwnKeysAreCompositeKeys()

        /// <summary>
        /// The account CA and the ticket issuer of an EMSP configured to say
        /// nothing: of ML-DSA-44-Ed25519, in files of their own, their
        /// certificates self-signed with the composite and handed out so.
        /// </summary>
        [Test]
        public async Task TheOwnKeysAreCompositeKeys()
        {

            using var http    = await SignedUp("alice");

            var issuerPEM     = await http.GetStringAsync("/api/v1/tickets/issuer.pem");
            var caPEM         = await http.GetStringAsync("/api/v1/account-keys/ca.pem");

            var issuer        = Certificate(issuerPEM);
            var ca            = Certificate(caPEM);

            Assert.Multiple(() => {

                Assert.That(EMSP.SignatureAlgorithms,          Is.EqualTo(new[] { COSEAlgorithm.MLDsa44Ed25519 }));
                Assert.That(EMSP.TicketIssuer.Algorithm,       Is.EqualTo(COSEAlgorithm.MLDsa44Ed25519));
                Assert.That(EMSP.AccountCA.   Algorithm,       Is.EqualTo(COSEAlgorithm.MLDsa44Ed25519));
                Assert.That(EMSP.TicketIssuers,                Has.Count.EqualTo(1));

                Assert.That(EMSP.TicketIssuer.CertificatePath, Does.EndWith("ticket_issuer.ml-dsa-44-ed25519.cert.pem"));
                Assert.That(File.Exists(EMSP.TicketIssuer.CertificatePath.Replace(".cert.pem", ".key.pem")), Is.True);

                Assert.That(issuer.SigAlgOid,                  Is.EqualTo(composite.ObjectIdentifier));
                Assert.That(ca.    SigAlgOid,                  Is.EqualTo(composite.ObjectIdentifier));

                Assert.That(CompositeMLDsaX509.TryParsePublicKey(issuer.SubjectPublicKeyInfo, out var issuerKey), Is.True);
                Assert.That(CompositeMLDsaX509.TryVerify(issuer, issuerKey!),                                     Is.True, "the issuer is not self-signed with its key");

                Assert.That(CompositeMLDsaX509.TryParsePublicKey(ca.SubjectPublicKeyInfo, out var caKey),         Is.True);
                Assert.That(CompositeMLDsaX509.TryVerify(ca, caKey!),                                             Is.True, "the CA is not self-signed with its key");
                Assert.That(ca.GetBasicConstraints(),                                                             Is.GreaterThanOrEqualTo(0), "the CA is no CA");

                Assert.That(EMSP.TicketIssuer.Fingerprint,     Is.EqualTo(Convert.ToHexString(SHA256.HashData(issuer.GetEncoded()))));

            });

        }

        #endregion

        #region ACompositeKeyIsCertifiedByTheCompositeCA()

        /// <summary>
        /// A signing request of a composite key, signed with it: a
        /// certificate to the account of that key, signed by the account CA
        /// with the composite.
        /// </summary>
        [Test]
        public async Task ACompositeKeyIsCertifiedByTheCompositeCA()
        {

            using var alice          = await SignedUp("alice");
            var (key, id, pem)       = await CompositeAccountKey(alice, "Laptop");

            var certificate          = Certificate(pem);
            var ca                   = Certificate(await alice.GetStringAsync("/api/v1/account-keys/ca.pem"));

            Assert.That(CompositeMLDsaX509.TryParsePublicKey(ca.SubjectPublicKeyInfo, out var caKey), Is.True);

            using var dotNet         = X509Certificate2.CreateFromPem(pem);

            Assert.Multiple(() => {

                Assert.That(certificate.SigAlgOid,                                         Is.EqualTo(composite.ObjectIdentifier));
                Assert.That(CompositeMLDsaX509.TryVerify(certificate, caKey!),             Is.True,  "it is not signed by the account CA");
                Assert.That(CompositeMLDsaX509.TryVerify(certificate, key.GetPublicKey()), Is.False, "it is signed by the account key");

                Assert.That(CompositeMLDsaX509.TryParsePublicKey(certificate.SubjectPublicKeyInfo, out var certified), Is.True);
                Assert.That(certified,                                                     Is.EqualTo(key.GetPublicKey()), "it certifies another key");

                Assert.That(dotNet.GetNameInfo(X509NameType.SimpleName, false),            Is.EqualTo("alice"));
                Assert.That(certificate.IssuerDN.ToString(),                               Is.EqualTo(ca.SubjectDN.ToString()));
                Assert.That(certificate.GetKeyUsage()?[0],                                 Is.True,  "not for signing");
                Assert.That(certificate.GetKeyUsage()?[5],                                 Is.False, "for certificates");
                Assert.That(certificate.GetBasicConstraints(),                             Is.EqualTo(-1), "a CA");
                Assert.That(id,                                                            Is.EqualTo(Convert.ToHexString(SHA256.HashData(certificate.GetEncoded()))));

            });

        }

        #endregion

        #region ARequestThatIsNotTheKeysIsRefused()

        /// <summary>
        /// A composite signing request whose signature is not by the key it
        /// carries proves nothing, and is refused.
        /// </summary>
        [Test]
        public async Task ARequestThatIsNotTheKeysIsRefused()
        {

            using var alice  = await SignedUp("alice");

            var key          = CompositeMLDsaPrivateKeyParameters.Generate(composite, new SecureRandom());
            var other        = CompositeMLDsaPrivateKeyParameters.Generate(composite, new SecureRandom());

            var forged       = new Pkcs10CertificationRequest(
                                   new CompositeMLDsaX509.SignatureFactory(other),
                                   new X509Name("CN=whoever"),
                                   key.GetPublicKey().ToSubjectPublicKeyInfo(),
                                   null
                               );

            var answer       = await alice.PostAsync("/api/v1/account-keys", JSONBody(new JProperty("csr", SigningKey.PEM("CERTIFICATE REQUEST", forged.GetEncoded()))));

            Assert.Multiple(async () => {
                Assert.That(answer.StatusCode,                         Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That(await answer.Content.ReadAsStringAsync(),  Does.Contain("not by the key it carries"));
                Assert.That(EMSP.AccountCertificates.All,              Is.Empty);
            });

        }

        #endregion

        #region AKeyOnP256IsRefusedWhereES256IsNotListed()

        /// <summary>
        /// A key on P-256 - ES256 - is accepted where the configuration lists
        /// it, and is refused where it says nothing.
        /// </summary>
        [Test]
        public async Task AKeyOnP256IsRefusedWhereES256IsNotListed()
        {

            using var alice  = await SignedUp("alice");
            using var key    = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var csr          = new CertificateRequest("CN=whoever", key, HashAlgorithmName.SHA256).CreateSigningRequestPem();

            var answer       = await alice.PostAsync("/api/v1/account-keys", JSONBody(new JProperty("csr", csr)));

            Assert.Multiple(async () => {
                Assert.That(answer.StatusCode,                         Is.EqualTo(HttpStatusCode.BadRequest));
                Assert.That(await answer.Content.ReadAsStringAsync(),  Does.Contain("ML-DSA-44-Ed25519"));
                Assert.That(EMSP.AccountCertificates.All,              Is.Empty);
            });

        }

        #endregion

        #region ACompositeTicketOfVersion3IsSigned()

        /// <summary>
        /// A ticket of version 3 with a composite key, signed by it and by a
        /// composite account key: signed by the ticket issuer with the
        /// composite, the account's signature taken off.
        /// </summary>
        [Test]
        public async Task ACompositeTicketOfVersion3IsSigned()
        {

            using var alice        = await SignedUp("alice");
            var (account, id, _)   = await CompositeAccountKey(alice);
            var ticketKey          = CompositeMLDsaPrivateKeyParameters.Generate(composite, new SecureRandom());

            var ticket             = Ticket(ticketKey);
            var request            = Request(ticket, ticketKey, account, Convert.FromHexString(id));

            var answer             = await alice.PostAsync("/api/v1/tickets", JSONBody(new JProperty("request", Convert.ToBase64String(request))));
            var body               = JObject.Parse(await answer.Content.ReadAsStringAsync());

            Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.Created), body.ToString());

            var signed             = Convert.FromBase64String(body.Value<String>("ticket")!);
            var issuer             = Certificate(await alice.GetStringAsync("/api/v1/tickets/issuer.pem"));

            Assert.That(CompositeMLDsaX509.TryParsePublicKey(issuer.SubjectPublicKeyInfo, out var issuerKey), Is.True);
            Assert.That(COSESign.TryParse(signed, out var message, out var error),                           Is.True, error);
            Assert.That(ChargingTicket.TryDecode(message!.Payload!, out var decoded, out error),              Is.True, error);

            Assert.Multiple(() => {

                Assert.That(decoded!.Version,                                                         Is.EqualTo(3));
                Assert.That(decoded.Key.KeyType,                                                      Is.EqualTo(COSEKeyType.AKP));
                Assert.That(message.Signatures,                                                       Has.Count.EqualTo(2));
                Assert.That(message.Signatures[0].ProtectedHeader.Algorithm,                          Is.EqualTo(COSEAlgorithm.MLDsa44Ed25519));
                Assert.That(message.Signatures[1].ProtectedHeader.Algorithm,                          Is.EqualTo(COSEAlgorithm.MLDsa44Ed25519));
                Assert.That(ChargingTicket.KeyIdOf(message.Signatures[1]),                             Is.EqualTo(EMSP.TicketIssuer.KeyId));

                Assert.That(ChargingTicket.Verifies(ticketKey.GetPublicKey(), message, message.Signatures[0], COSEAlgorithm.MLDsa44Ed25519), Is.True,  "the ticket's own signature is gone");
                Assert.That(ChargingTicket.Verifies(issuerKey!,               message, message.Signatures[1], COSEAlgorithm.MLDsa44Ed25519), Is.True,  "not signed by the ticket issuer");
                Assert.That(ChargingTicket.Verifies(issuerKey!,               message, message.Signatures[1], COSEAlgorithm.ES256),          Is.False, "a composite signature taken as ES256");
                Assert.That(message.Signatures.Any(signature => ChargingTicket.Verifies(account.GetPublicKey(), message, signature, COSEAlgorithm.MLDsa44Ed25519)), Is.False, "the account's signature is still in it");

            });

        }

        #endregion

        #region ATicketRequestIsRefusedFor(What)

        /// <summary>
        /// What a ticket request of composite keys may not be: of version 2,
        /// which has a key on P-256 alone; with a ticket key on P-256, where
        /// ES256 is not accepted; with an account signature that names ES256
        /// for a composite key.
        /// </summary>
        [TestCase("version 2")]
        [TestCase("a ticket key on P-256")]
        [TestCase("an account signature named ES256")]
        public async Task ATicketRequestIsRefusedFor(String What)
        {

            using var alice        = await SignedUp("alice");
            var (account, id, _)   = await CompositeAccountKey(alice);
            var ticketKey          = CompositeMLDsaPrivateKeyParameters.Generate(composite, new SecureRandom());

            Byte[] request;

            switch (What)
            {

                case "version 2":
                    request = Request(Ticket(ticketKey) with { Version = 2 }, ticketKey, account, Convert.FromHexString(id), Check: false);
                    break;

                case "a ticket key on P-256":
                    using (var ecKey = ECDsa.Create(ECCurve.NamedCurves.nistP256))
                    {

                        var ecPrivate  = PrivateKeyFactory.CreateKey(ecKey.ExportPkcs8PrivateKey());
                        var ecPublic   = (Org.BouncyCastle.Crypto.Parameters.ECPublicKeyParameters) PublicKeyFactory.CreateKey(ecKey.ExportSubjectPublicKeyInfo());
                        var now        = DateTimeOffset.UtcNow;

                        var ticket     = new ChargingTicket(
                                             RandomNumberGenerator.GetBytes(16),
                                             "DE*GDF",
                                             COSEKey.From(ecPublic),
                                             DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds()),
                                             DateTimeOffset.FromUnixTimeSeconds(now.AddDays(1).ToUnixTimeSeconds())
                                         );

                        request = COSESign.Sign(ticket.Encode(),
                                                ecPrivate,
                                                ChargingTicket.SignatureHeader(COSEAlgorithm.ES256, ChargingTicket.TicketKeyId),
                                                BodyProtectedHeader: ChargingTicket.BodyHeader).
                                      AddSignature(account, ChargingTicket.SignatureHeader(COSEAlgorithm.MLDsa44Ed25519, Convert.FromHexString(id))).
                                      ToByteArray();

                    }
                    break;

                default:
                    request = COSESign.Sign(Ticket(ticketKey).Encode(),
                                            ticketKey,
                                            ChargingTicket.SignatureHeader(COSEAlgorithm.MLDsa44Ed25519, ChargingTicket.TicketKeyId),
                                            BodyProtectedHeader: ChargingTicket.BodyHeader).
                                  AddSignature(account, ChargingTicket.SignatureHeader(COSEAlgorithm.MLDsa44Ed25519, Convert.FromHexString(id))).
                                  ToByteArray();
                    // The account's signature, its header rewritten to name ES256: no longer what was signed, and of no algorithm of its key.
                    request = RenamedAlgorithm(request, 1, COSEAlgorithm.ES256);
                    break;

            }

            var answer             = await alice.PostAsync("/api/v1/tickets", JSONBody(new JProperty("request", Convert.ToBase64String(request))));

            Assert.Multiple(async () => {
                Assert.That(answer.StatusCode,          Is.EqualTo(HttpStatusCode.BadRequest), await answer.Content.ReadAsStringAsync());
                Assert.That(EMSP.IssuedTickets.All,     Is.Empty);
            });

        }

        #endregion

        #region AStartRequestOfACompositeTicketKeyIsCountersignedWithTheComposite()

        /// <summary>
        /// A start request signed by a composite ticket key is the ticket
        /// key's - and no other key's - and is countersigned by the composite
        /// ticket issuer, its token in the protected header.
        /// </summary>
        [Test]
        public void AStartRequestOfACompositeTicketKeyIsCountersignedWithTheComposite()
        {

            var ticketKey   = CompositeMLDsaPrivateKeyParameters.Generate(composite, new SecureRandom());
            var otherKey    = CompositeMLDsaPrivateKeyParameters.Generate(composite, new SecureRandom());
            var cosePublic  = COSEKey.From(ticketKey.GetPublicKey(), Algorithm: COSEAlgorithm.MLDsa44Ed25519);
            var coseOther   = COSEKey.From(otherKey. GetPublicKey(), Algorithm: COSEAlgorithm.MLDsa44Ed25519);

            var payload     = CBORValue.FromMap(new List<KeyValuePair<CBORValue, CBORValue>> {
                                  new ("typ",     TicketRequest.StartType),
                                  new ("v",       TicketRequest.Version),
                                  new ("ticket",  RandomNumberGenerator.GetBytes(32)),
                                  new ("evse",    "DE*GEF*E1*1"),
                                  new ("at",      DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
                                  new ("nonce",   RandomNumberGenerator.GetBytes(16))
                              }).ToByteArray(new CBORWriterOptions { Deterministic = true });

            var bytes       = COSESign.Sign(payload,
                                            ticketKey,
                                            ChargingTicket.SignatureHeader(COSEAlgorithm.MLDsa44Ed25519, ChargingTicket.TicketKeyId),
                                            BodyProtectedHeader: new COSEHeaders((COSEHeaderLabel.ContentType, CBORValue.FromText(TicketRequest.StartContentType)))).
                                  ToByteArray();

            Assert.That(TicketRequest.TryParse(bytes, TicketRequest.StartType, out var request, out var error), Is.True, error);

            var countersigned = request!.Countersign(EMSP.TicketIssuer, "T-0123456789ABCDEF", "R-1", DateTimeOffset.UtcNow);

            Assert.That(COSESign.TryParse(countersigned, out var message, out error), Is.True, error);

            Assert.Multiple(() => {
                Assert.That(request!.IsSignedBy(cosePublic),                                                                                      Is.True,  "not by the ticket key");
                Assert.That(request.IsSignedBy(coseOther),                                                                                        Is.False, "by another key");
                Assert.That(message!.Signatures,                                                                                                  Has.Count.EqualTo(2));
                Assert.That(message.Signatures[1].ProtectedHeader.Algorithm,                                                                      Is.EqualTo(COSEAlgorithm.MLDsa44Ed25519));
                Assert.That(ChargingTicket.Verifies(EMSP.TicketIssuer.COSEPublicKey, message, message.Signatures[1], COSEAlgorithm.MLDsa44Ed25519), Is.True, "not countersigned by the issuer");
            });

        }

        #endregion

        #region TheCompositeKeysAreTheSameAfterARestart_BesideTheES256Ones()

        /// <summary>
        /// A composite key read again is the same key, in files beside those
        /// of a key on P-256 of the same name, which stay what they are.
        /// </summary>
        [Test]
        public void TheCompositeKeysAreTheSameAfterARestart_BesideTheES256Ones()
        {

            var directory  = Path.Combine(Directory, "composite-again");
            var subject    = new X500DistinguishedName("CN=Test Issuer");
            var now        = DateTimeOffset.UtcNow;

            using var es256  = SigningKey.OpenOrCreate(directory, "issuer", COSEAlgorithm.ES256,          subject, false, TimeSpan.FromDays(10), now);
            using var first  = SigningKey.OpenOrCreate(directory, "issuer", COSEAlgorithm.MLDsa44Ed25519, subject, false, TimeSpan.FromDays(10), now);
            using var again  = SigningKey.OpenOrCreate(directory, "issuer", COSEAlgorithm.MLDsa44Ed25519, subject, false, TimeSpan.FromDays(10), now);
            using var es256b = SigningKey.OpenOrCreate(directory, "issuer", COSEAlgorithm.ES256,          subject, false, TimeSpan.FromDays(10), now);

            Assert.Multiple(() => {

                Assert.That(first.WasCreated,                  Is.True);
                Assert.That(again.WasCreated,                  Is.False);
                Assert.That(again.Fingerprint,                 Is.EqualTo(first.Fingerprint));
                Assert.That(again.COSEKey,                     Is.InstanceOf<CompositeMLDsaPrivateKeyParameters>());
                Assert.That(es256b.WasCreated,                 Is.False);
                Assert.That(es256b.Fingerprint,                Is.EqualTo(es256.Fingerprint));
                Assert.That(es256.Fingerprint,                 Is.Not.EqualTo(first.Fingerprint));

                Assert.That(File.Exists(Path.Combine(directory, "issuer.cert.pem")),                      Is.True);
                Assert.That(File.Exists(Path.Combine(directory, "issuer.ml-dsa-44-ed25519.cert.pem")),    Is.True);
                Assert.That(File.ReadAllText(Path.Combine(directory, "issuer.ml-dsa-44-ed25519.key.pem")), Does.StartWith("-----BEGIN PRIVATE KEY-----"));

            });

            File.Copy(Path.Combine(directory, "issuer.cert.pem"), Path.Combine(directory, "issuer.ml-dsa-44-ed25519.cert.pem"), overwrite: true);

            Assert.That(() => SigningKey.OpenOrCreate(directory, "issuer", COSEAlgorithm.MLDsa44Ed25519, subject, false, TimeSpan.FromDays(10), now),
                        Throws.InvalidOperationException, "a composite key read with a certificate on P-256");

        }

        #endregion

        #region TheSignatureAlgorithmsAreRead(JSON, Expected) / AreRefused(JSON)

        [TestCase("""{ "signatureAlgorithms": [ "es256", "ML-DSA-44-Ed25519", "ES256" ] }""", "ES256,ML-DSA-44-Ed25519")]
        [TestCase("""{ "signatureAlgorithms": [ "ml-dsa-44-ed25519" ] }""",                    "ML-DSA-44-Ed25519")]
        [TestCase("""{ }""",                                                                     "")]
        public void TheSignatureAlgorithmsAreRead(String JSON, String Expected)
        {

            Assert.That(ContractsConfiguration.TryParse(JObject.Parse(JSON), out var configuration, out var error), Is.True, error);

            Assert.Multiple(() => {
                Assert.That(String.Join(",", configuration!.SignatureAlgorithms?.Select(algorithm => algorithm.Name) ?? []), Is.EqualTo(Expected));
                Assert.That(ContractsConfiguration.TryParse(configuration.ToJSON(), out var again, out var againError),     Is.True, againError);
                Assert.That(again!.SignatureAlgorithms,                                                                      Is.EqualTo(configuration.SignatureAlgorithms));
            });

        }

        [TestCase("""{ "signatureAlgorithms": [ "ES384" ] }""")]
        [TestCase("""{ "signatureAlgorithms": [ "ML-DSA-44" ] }""")]
        [TestCase("""{ "signatureAlgorithms": [ ] }""")]
        [TestCase("""{ "signatureAlgorithms": "ES256" }""")]
        public void TheSignatureAlgorithmsAreRefused(String JSON)
        {
            Assert.That(ContractsConfiguration.TryParse(JObject.Parse(JSON), out _, out var error), Is.False, JSON);
            Assert.That(error, Does.Contain("signatureAlgorithms"));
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

        #region (internal static) CompositeAccountKey(HTTP, Label = null)

        /// <summary>
        /// A composite key made here, certified as the account's: the key,
        /// the certificate's id and the certificate.
        /// </summary>
        internal static async Task<(CompositeMLDsaPrivateKeyParameters Key, String Id, String PEM)> CompositeAccountKey(HttpClient  HTTP,
                                                                                                                       String?     Label   = null)
        {

            var key     = CompositeMLDsaPrivateKeyParameters.Generate(composite, new SecureRandom());

            var csr     = new Pkcs10CertificationRequest(
                              new CompositeMLDsaX509.SignatureFactory(key),
                              new X509Name("CN=whoever"),
                              key.GetPublicKey().ToSubjectPublicKeyInfo(),
                              null
                          );

            var answer  = await HTTP.PostAsync("/api/v1/account-keys", JSONBody(new JProperty("csr",   SigningKey.PEM("CERTIFICATE REQUEST", csr.GetEncoded())),
                                                                                new JProperty("label", Label)));
            var body    = JObject.Parse(await answer.Content.ReadAsStringAsync());

            Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.Created), body.ToString());

            return (key, body["accountCertificate"]!.Value<String>("id")!, body.Value<String>("certificate")!);

        }

        #endregion

        #region (internal static) Ticket(Key) / Request(Ticket, TicketKey, AccountKey, AccountKeyId)

        /// <summary>A ticket of version 3 for this EMSP from now for a day, with a fresh id and a composite key.</summary>
        internal static ChargingTicket Ticket(CompositeMLDsaPrivateKeyParameters Key)
        {

            var now = DateTimeOffset.UtcNow;

            return new ChargingTicket(
                       RandomNumberGenerator.GetBytes(16),
                       "DE*GDF",
                       COSEKey.From(Key.GetPublicKey(), Algorithm: COSEAlgorithm.MLDsa44Ed25519),
                       DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds()),
                       DateTimeOffset.FromUnixTimeSeconds(now.AddDays(1).ToUnixTimeSeconds())
                   );

        }

        /// <summary>
        /// A ticket request as a driver's browser makes one: the ticket signed
        /// with the composite ticket key and with a composite account key.
        /// </summary>
        internal static Byte[] Request(ChargingTicket                      Ticket,
                                      CompositeMLDsaPrivateKeyParameters  TicketKey,
                                      CompositeMLDsaPrivateKeyParameters  AccountKey,
                                      Byte[]                              AccountKeyId,
                                      Boolean                             Check   = true)
        {

            var payload = Ticket.Encode();

            if (Check)
                Assert.That(ChargingTicket.TryDecode(payload, out _, out var error), Is.True, error);

            return COSESign.Sign(payload,
                                 TicketKey,
                                 ChargingTicket.SignatureHeader(COSEAlgorithm.MLDsa44Ed25519, ChargingTicket.TicketKeyId),
                                 BodyProtectedHeader: ChargingTicket.BodyHeader).
                       AddSignature(AccountKey, ChargingTicket.SignatureHeader(COSEAlgorithm.MLDsa44Ed25519, AccountKeyId)).
                       ToByteArray();

        }

        #endregion

        #region (private static) RenamedAlgorithm(Request, Index, Algorithm)

        /// <summary>
        /// A COSE_Sign with the protected header of one of its signatures
        /// rewritten to name another algorithm - its signature as it was.
        /// </summary>
        private static Byte[] RenamedAlgorithm(Byte[]         Request,
                                               Int32          Index,
                                               COSEAlgorithm  Algorithm)
        {

            Assert.That(COSESign.TryParse(Request, out var message, out var error), Is.True, error);

            var signatures = message!.Signatures.Select((signature, index) =>
                                 index == Index
                                     ? new COSESignature(ChargingTicket.SignatureHeader(Algorithm, signature.ProtectedHeader.KeyIdentifier!).ToProtectedByteArray(),
                                                         null,
                                                         signature.Signature)
                                     : signature
                             ).ToArray();

            return new COSESign(message.ProtectedHeaderBytes, null, message.Payload, signatures).ToByteArray();

        }

        #endregion

        #region (internal static) Certificate(PEM)

        internal static Org.BouncyCastle.X509.X509Certificate Certificate(String PEM)
            => new X509CertificateParser().ReadCertificate(SigningKey.FromPEM(PEM, "CERTIFICATE"));

        #endregion

    }

}
