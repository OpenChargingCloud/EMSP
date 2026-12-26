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

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.Pkcs;
using Org.BouncyCastle.Asn1.Sec;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Operators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;
using Org.BouncyCastle.X509.Extension;

using org.GraphDefined.Vanaheimr.Illias;

using cloud.charging.open.EMSP.Contracts;
using org.GraphDefined.Vanaheimr.COSE;

using BCX509Certificate = Org.BouncyCastle.X509.X509Certificate;

#endregion

namespace cloud.charging.open.EMSP.Tickets
{

    /// <summary>
    /// A key of this EMSP's own and the self-signed certificate that says
    /// whose it is: made at the first start, and read at every start after -
    /// a key made afresh would make everything it signed worthless.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two kinds of them: the authority the drivers' account certificates
    /// are signed by, and the key that signs the charging tickets, whose
    /// certificate a charge point operator holds to believe them. In a
    /// directory below "pki", as "&lt;name&gt;.key.pem" - PKCS#8, readable by
    /// its owner alone - and "&lt;name&gt;.cert.pem".
    /// </para>
    /// <para>
    /// Of either algorithm of <see cref="TicketAlgorithms"/>: a key of
    /// ML-DSA-44 and Ed25519 as one composite [RFC 10073] in files named
    /// "&lt;name&gt;.ml-dsa-44-ed25519.*", or a key on P-256 in the files
    /// without a suffix that were there before, so that those are read as
    /// they were.
    /// </para>
    /// </remarks>
    public sealed class SigningKey : IDisposable
    {

        #region Properties

        /// <summary>The algorithm it signs with, in COSE as in X.509.</summary>
        public COSEAlgorithm           Algorithm        { get; }

        /// <summary>The private key, as Styx's COSE and Bouncy Castle sign with it.</summary>
        public AsymmetricKeyParameter  COSEKey          { get; }

        /// <summary>Its public key, as Styx's COSE and Bouncy Castle check a signature with it.</summary>
        public AsymmetricKeyParameter  COSEPublicKey    { get; }

        /// <summary>The certificate, self-signed.</summary>
        public BCX509Certificate       Certificate      { get; }

        /// <summary>The certificate in PEM, as it is handed out.</summary>
        public String                  CertificatePEM   { get; }

        /// <summary>The certificate's DER.</summary>
        public Byte[]                  CertificateDER   { get; }

        /// <summary>Who the certificate says it is, as a sentence names it.</summary>
        public String                  Subject
            => Certificate.SubjectDN.ToString();

        /// <summary>Until when the certificate is good.</summary>
        public DateTimeOffset          NotAfter
            => new (DateTime.SpecifyKind(Certificate.NotAfter.ToUniversalTime(), DateTimeKind.Utc));

        /// <summary>The SHA-256 of the certificate: the "kid" of what it signs.</summary>
        public Byte[]                  KeyId            { get; }

        /// <summary>The key id in hex, as people compare it.</summary>
        public String                  Fingerprint
            => Convert.ToHexString(KeyId);

        /// <summary>Where the certificate is, to be handed on.</summary>
        public String                  CertificatePath  { get; }

        /// <summary>Whether it was made at this start.</summary>
        public Boolean                 WasCreated       { get; }

        #endregion

        #region Constructor(s)

        private SigningKey(COSEAlgorithm           Algorithm,
                           AsymmetricKeyParameter  PrivateKey,
                           AsymmetricKeyParameter  PublicKey,
                           BCX509Certificate       Certificate,
                           String                  CertificatePath,
                           Boolean                 WasCreated)
        {

            this.Algorithm        = Algorithm;
            this.COSEKey          = PrivateKey;
            this.COSEPublicKey    = PublicKey;
            this.Certificate      = Certificate;
            this.CertificateDER   = Certificate.GetEncoded();
            this.CertificatePEM   = PEM("CERTIFICATE", CertificateDER);
            this.KeyId            = SHA256.HashData(CertificateDER);
            this.CertificatePath  = CertificatePath;
            this.WasCreated       = WasCreated;

        }

        #endregion


        #region SignatureFactory()

        /// <summary>
        /// What Bouncy Castle issues a certificate with, signed by this key.
        /// </summary>
        public ISignatureFactory SignatureFactory()

            => COSEKey is CompositeMLDsaPrivateKeyParameters composite
                   ? new CompositeMLDsaX509.SignatureFactory(composite)
                   : new Asn1SignatureFactory("SHA256WITHECDSA", COSEKey);

        #endregion

        #region SubjectKeyIdentifier

        /// <summary>
        /// The subject key identifier of the certificate, to name it as the
        /// authority of the certificates it signs.
        /// </summary>
        public Byte[] SubjectKeyIdentifier
            => Org.BouncyCastle.Asn1.X509.SubjectKeyIdentifier.GetInstance(
                   Certificate.GetExtensionParsedValue(X509Extensions.SubjectKeyIdentifier)
               ).GetKeyIdentifier();

        #endregion


        #region (static) OpenOrCreate(Directory, Name, Algorithm, Subject, IsAuthority, Validity, Now)

        /// <summary>
        /// The key of the given name and algorithm in the given directory:
        /// read where its two files are, made where neither is - and refused
        /// where only one of them is, which is a key half lost.
        /// </summary>
        public static SigningKey OpenOrCreate(String                  Directory,
                                              String                  Name,
                                              COSEAlgorithm           Algorithm,
                                              X500DistinguishedName   Subject,
                                              Boolean                 IsAuthority,
                                              TimeSpan                Validity,
                                              DateTimeOffset          Now)
        {

            if (!TicketAlgorithms.Known.Contains(Algorithm))
                throw new ArgumentException($"A key of this EMSP is of {TicketAlgorithms.Names(TicketAlgorithms.Known)}, not of {Algorithm.Name}.", nameof(Algorithm));

            System.IO.Directory.CreateDirectory(Directory);

            var stem      = Name + TicketAlgorithms.FileSuffix(Algorithm);
            var keyPath   = Path.Combine(Directory, $"{stem}.key.pem");
            var certPath  = Path.Combine(Directory, $"{stem}.cert.pem");

            var present   = (File.Exists(keyPath) ? 1 : 0) + (File.Exists(certPath) ? 1 : 0);

            if (present == 1)
                throw new InvalidOperationException($"Of '{keyPath}' and '{certPath}' one is there and the other is not. Restore the missing one, or remove both to have a new key made - which makes everything the old one signed worthless.");

            if (present == 2)
                return Open(Algorithm, keyPath, certPath);

            #region Made

            var random       = new SecureRandom();

            AsymmetricKeyParameter  privateKey;
            AsymmetricKeyParameter  publicKey;
            SubjectPublicKeyInfo    subjectPublicKeyInfo;
            PrivateKeyInfo          privateKeyInfo;

            if (Algorithm.CompositeParameters is CompositeMLDsaParameters composite)
            {

                var made              = CompositeMLDsaPrivateKeyParameters.Generate(composite, random);
                var madePublic        = made.GetPublicKey();

                privateKey            = made;
                publicKey             = madePublic;
                subjectPublicKeyInfo  = madePublic.ToSubjectPublicKeyInfo();
                privateKeyInfo        = made.ToPrivateKeyInfo();

            }
            else
            {

                var generator         = new ECKeyPairGenerator("EC");
                generator.Init(new ECKeyGenerationParameters(SecObjectIdentifiers.SecP256r1, random));

                var pair              = generator.GenerateKeyPair();

                privateKey            = pair.Private;
                publicKey             = pair.Public;
                subjectPublicKeyInfo  = SubjectPublicKeyInfoFactory.CreateSubjectPublicKeyInfo(pair.Public);
                privateKeyInfo        = PrivateKeyInfoFactory.CreatePrivateKeyInfo(pair.Private);

            }

            var name         = X509Name.GetInstance(Asn1Object.FromByteArray(Subject.RawData));
            var serial       = RandomNumberGenerator.GetBytes(16);
            serial[0]       &= 0x7F;

            var generator509 = new X509V3CertificateGenerator();
            generator509.SetSerialNumber   (new BigInteger(1, serial));
            generator509.SetIssuerDN       (name);
            generator509.SetSubjectDN      (name);
            generator509.SetNotBefore      (Now.AddMinutes(-1).UtcDateTime);
            generator509.SetNotAfter       (Now.Add(Validity). UtcDateTime);
            generator509.SetSubjectPublicKeyInfo(subjectPublicKeyInfo);
            generator509.AddExtension      (X509Extensions.BasicConstraints,     true,  new BasicConstraints(IsAuthority));
            generator509.AddExtension      (X509Extensions.KeyUsage,             true,  new KeyUsage(IsAuthority ? KeyUsage.KeyCertSign | KeyUsage.CrlSign | KeyUsage.DigitalSignature
                                                                                                                 : KeyUsage.DigitalSignature));
            generator509.AddExtension      (X509Extensions.SubjectKeyIdentifier, false, X509ExtensionUtilities.CreateSubjectKeyIdentifier(subjectPublicKeyInfo));

            var certificate  = generator509.Generate(
                                   privateKey is CompositeMLDsaPrivateKeyParameters compositeKey
                                       ? new CompositeMLDsaX509.SignatureFactory(compositeKey, random)
                                       : new Asn1SignatureFactory("SHA256WITHECDSA", privateKey, random)
                               );

            OwnerOnlyFile.Write(keyPath,  PEM("PRIVATE KEY", privateKeyInfo.GetDerEncoded()));
            File.WriteAllText  (certPath, PEM("CERTIFICATE", certificate.GetEncoded()));

            return new SigningKey(Algorithm, privateKey, publicKey, certificate, certPath, WasCreated: true);

            #endregion

        }

        #endregion

        #region (private static) Open(Algorithm, KeyPath, CertificatePath)

        private static SigningKey Open(COSEAlgorithm  Algorithm,
                                       String         KeyPath,
                                       String         CertificatePath)
        {

            try
            {

                var privateKeyInfo  = PrivateKeyInfo.GetInstance(FromPEM(File.ReadAllText(KeyPath), "PRIVATE KEY"));
                var certificate     = new X509CertificateParser().ReadCertificate(FromPEM(File.ReadAllText(CertificatePath), "CERTIFICATE"))
                                          ?? throw new InvalidDataException("there is no certificate in it");

                if (!TicketAlgorithms.TryReadPublicKey(certificate.SubjectPublicKeyInfo, out var algorithm, out var publicKey) || algorithm != Algorithm)
                    throw new InvalidDataException($"the certificate's key is not of {Algorithm.Name}");

                AsymmetricKeyParameter privateKey;

                if (Algorithm.CompositeParameters is not null)
                {

                    if (!CompositeMLDsaX509.TryParsePrivateKey(privateKeyInfo, out var composite))
                        throw new InvalidDataException($"the key is not of {Algorithm.Name}");

                    if (!composite.GetPublicKey().Equals(publicKey))
                        throw new KeyMismatchException();

                    privateKey = composite;

                }
                else
                {

                    if (PrivateKeyFactory.CreateKey(privateKeyInfo) is not ECPrivateKeyParameters ec)
                        throw new InvalidDataException($"the key is not of {Algorithm.Name}");

                    if (!ec.Parameters.G.Multiply(ec.D).Normalize().Equals(((ECPublicKeyParameters) publicKey).Q.Normalize()))
                        throw new KeyMismatchException();

                    privateKey = ec;

                }

                return new SigningKey(Algorithm, privateKey, publicKey, certificate, CertificatePath, WasCreated: false);

            }
            catch (KeyMismatchException)
            {
                throw new InvalidOperationException($"'{KeyPath}' and '{CertificatePath}' could not be read as a key and its certificate: the key is not the certificate's");
            }
            catch (Exception e) when (e is not InvalidOperationException)
            {
                throw new InvalidOperationException($"'{KeyPath}' and '{CertificatePath}' could not be read as a key and its certificate: {e.Message}", e);
            }

        }

        private sealed class KeyMismatchException : Exception;

        #endregion


        #region (static) PEM(Label, DER) / FromPEM(Text, Label)

        /// <summary>
        /// DER in PEM, one line at the end.
        /// </summary>
        public static String PEM(String  Label,
                                 Byte[]  DER)

            => new String(PemEncoding.Write(Label, DER)) + "\n";

        /// <summary>
        /// The DER of the first PEM block of the given label in a text.
        /// </summary>
        public static Byte[] FromPEM(String  Text,
                                     String  Label)
        {

            var rest = Text.AsSpan();

            while (PemEncoding.TryFind(rest, out var fields))
            {

                if (rest[fields.Label].SequenceEqual(Label))
                    return Convert.FromBase64String(rest[fields.Base64Data].ToString());

                rest = rest[fields.Location.End..];

            }

            throw new InvalidDataException($"there is no \"{Label}\" in it");

        }

        #endregion


        #region Dispose()

        /// <summary>
        /// Nothing to let go of: the keys are Bouncy Castle's, in memory.
        /// </summary>
        public void Dispose()
        { }

        #endregion

    }

}
