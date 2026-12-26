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

using Newtonsoft.Json.Linq;

using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.X509;
using Org.BouncyCastle.X509.Extension;

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.Hermod.HTTP;

using cloud.charging.open.EMSP.OCPI;
using cloud.charging.open.EMSP.Tickets;

using cloud.charging.open.protocols.WWCP.Node.Logging;
using org.GraphDefined.Vanaheimr.COSE;

#endregion

namespace cloud.charging.open.EMSP
{

    /// <summary>
    /// A driver's long-term keys, and the charging tickets signed with them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An account certificate says that a key is a driver's: the driver's
    /// browser makes the key and a signing request, this EMSP signs a
    /// certificate to the account below its account CA, good for two years
    /// from a minute before it was made, and keeps it with the account. It
    /// opens nothing on its own - it is how a driver says "this is me".
    /// </para>
    /// <para>
    /// A charging ticket says that whoever holds a key may charge: the
    /// driver's browser makes a key pair for the ticket alone, writes the
    /// ticket - its id, this EMSP, the key, from when until when, its limits -
    /// and signs it twice, with the ticket key, to show it holds it, and with
    /// one of its account keys, to show whose it is. This EMSP checks both,
    /// takes the account's signature off, signs the ticket with its ticket
    /// issuer's key, and hands back the ticket signed by the ticket key and by
    /// itself. A charge point operator who believes the ticket issuer's
    /// certificate lets the holder of the ticket key charge, and learns
    /// nothing of who that is. This EMSP keeps whose it is, and no one else.
    /// </para>
    /// </remarks>
    public partial class EMSP
    {

        #region Data

        /// <summary>The directories below "pki" that hold the account CA and the ticket issuer.</summary>
        public const String  AccountsDirectoryName  = "accounts";
        public const String  TicketsDirectoryName   = "tickets";

        /// <summary>How long an account certificate is good for: two years.</summary>
        public static readonly TimeSpan  AccountCertificateValidity  = TimeSpan.FromDays(730);

        /// <summary>The longest a charging ticket may be good for.</summary>
        public static readonly TimeSpan  MaxTicketValidity           = TimeSpan.FromDays(30);

        /// <summary>How far a driver's clock may be behind this EMSP's when a ticket begins.</summary>
        public static readonly TimeSpan  TicketClockSkew             = TimeSpan.FromMinutes(5);

        /// <summary>
        /// The earliest a ticket asked for now may begin: the start of the
        /// day, in UTC - or five minutes ago, where that is earlier. An app
        /// that takes the start of the day, as every app does for a ticket of
        /// the offline profile, does not say the second it asked.
        /// </summary>
        public static DateTimeOffset EarliestTicketStart(DateTimeOffset Now)
        {

            var startOfDay = new DateTimeOffset(Now.UtcDateTime.Date, TimeSpan.Zero);

            return Now - TicketClockSkew < startOfDay
                       ? Now - TicketClockSkew
                       : startOfDay;

        }

        /// <summary>How long the two keys' own certificates are good for.</summary>
        private static readonly TimeSpan  OwnKeyValidity             = TimeSpan.FromDays(3653);

        #endregion

        #region Properties

        /// <summary>What the drivers' account certificates are signed by.</summary>
        public SigningKey                  AccountCA            { get; private set; } = default!;

        /// <summary>Every account certificate issued.</summary>
        public AccountCertificateRegistry  AccountCertificates  { get; private set; } = default!;

        /// <summary>What the charging tickets are signed by: the issuer of the first of the signature algorithms.</summary>
        public SigningKey                  TicketIssuer         { get; private set; } = default!;

        /// <summary>
        /// A ticket issuer of each of the signature algorithms, the first the
        /// one that signs: a ticket signed by any of them is believed, so that
        /// the tickets signed before the operator put another algorithm
        /// first stay good until they are over.
        /// </summary>
        public IReadOnlyList<SigningKey>   TicketIssuers        { get; private set; } = [];

        /// <summary>Every charging ticket signed.</summary>
        public IssuedTicketRegistry        IssuedTickets        { get; private set; } = default!;

        /// <summary>Who this EMSP is in a charging ticket: "DE*GDF".</summary>
        public String                      TicketParty
            => $"{PartyId.CountryCode}*{PartyId.PartyId}";

        #endregion


        #region (private) BuildTickets()

        /// <summary>
        /// The account CA and the ticket issuer, read or made below "pki", and
        /// the registries of what they signed.
        /// </summary>
        private void BuildTickets()
        {

            var now          = TimeProvider.GetUtcNow();

            X500DistinguishedName Subject(String CommonName)
            {
                var builder = new X500DistinguishedNameBuilder();
                builder.AddCountryOrRegion(PartyId.CountryCode.ToString());
                builder.AddOrganizationName(BusinessDetails.Name);
                builder.AddCommonName(CommonName);
                return builder.Build();
            }

            AccountCA            = SigningKey.OpenOrCreate(
                                       Path.Combine(PKIDirectory, AccountsDirectoryName),
                                       "account_ca",
                                       SignatureAlgorithms[0],
                                       Subject($"{BusinessDetails.Name} Account CA"),
                                       IsAuthority:  true,
                                       OwnKeyValidity,
                                       now
                                   );

            AccountCertificates  = new AccountCertificateRegistry(Path.Combine(PKIDirectory, AccountsDirectoryName, "certificates"));

            TicketIssuers        = SignatureAlgorithms.Select(algorithm => SigningKey.OpenOrCreate(
                                       Path.Combine(PKIDirectory, TicketsDirectoryName),
                                       "ticket_issuer",
                                       algorithm,
                                       Subject($"{BusinessDetails.Name} Charging Ticket Issuer"),
                                       IsAuthority:  false,
                                       OwnKeyValidity,
                                       now
                                   )).ToArray();

            TicketIssuer         = TicketIssuers[0];

            IssuedTickets        = new IssuedTicketRegistry(Path.Combine(PKIDirectory, TicketsDirectoryName, "issued"));

            // The tickets started on twice: see EMSP.TicketDoubleUses.cs.
            TicketDoubleUses     = new TicketDoubleUseLog  (Path.Combine(PKIDirectory, TicketsDirectoryName, "doubleUses"));

            // The roots of the CPOs, for the apps: see EMSP.OperatorRoots.cs.
            OperatorRoots        = new OperatorRootRegistry(Path.Combine(PKIDirectory, TicketsDirectoryName, "operators"));

            // The starts with the tickets: see EMSP.TicketStarts.cs.
            BuildTicketStarts();

            Log.Log(
                TicketIssuer.WasCreated ? LogLevel.Notice : LogLevel.Info,
                TicketIssuer.WasCreated
                    ? $"A charging ticket issuer of {TicketIssuer.Algorithm.Name} was made for {TicketParty}, fingerprint {TicketIssuer.Fingerprint}. Hand '{TicketIssuer.CertificatePath}' to every CPO that should believe this EMSP's charging tickets."
                    : $"The charging ticket issuer of {TicketIssuer.Algorithm.Name} (fingerprint {TicketIssuer.Fingerprint}) and the account CA of {AccountCA.Algorithm.Name} were read; {AccountCertificates.All.Count} account certificate(s) and {IssuedTickets.All.Count} ticket(s) on record; keys of {TicketAlgorithms.Names(SignatureAlgorithms)} accepted.",
                "tickets", "pki"
            );

        }

        #endregion


        #region IssueAccountCertificateAsync(User, CSR, Label)

        /// <summary>
        /// An account certificate for the key in a driver's signing request:
        /// made out to the account, good for two years from a minute ago.
        /// </summary>
        public Task<OCPIOperationResult> IssueAccountCertificateAsync(IUser    User,
                                                                      String?  CSR,
                                                                      String?  Label)
        {

            if (WhyNotActive(User.Id.ToString()) is String notActive)
                return Task.FromResult(OCPIOperationResult.Failed(notActive));

            if (String.IsNullOrWhiteSpace(CSR))
                return Task.FromResult(OCPIOperationResult.Failed("A 'csr' is required: a PKCS#10 certificate signing request in PEM, signed with the key it carries."));

            var label = Label?.Trim() is { Length: > 0 } trimmed ? trimmed : null;

            if (label is not null && (label.Length > 64 || label.Any(Char.IsControl)))
                return Task.FromResult(OCPIOperationResult.Failed("A key's label is one line of 64 characters at the most."));

            Pkcs10CertificationRequest request;

            try
            {
                request = new Pkcs10CertificationRequest(SigningKey.FromPEM(CSR, "CERTIFICATE REQUEST"));
            }
            catch (Exception e)
            {
                return Task.FromResult(OCPIOperationResult.Failed($"The signing request could not be read: {e.Message}"));
            }

            var requestKey = request.GetCertificationRequestInfo().SubjectPublicKeyInfo;

            if (!TicketAlgorithms.TryReadPublicKey(requestKey, out var algorithm, out _) || !SignatureAlgorithms.Contains(algorithm))
                return Task.FromResult(OCPIOperationResult.Failed($"An account key is a key of {TicketAlgorithms.Names(SignatureAlgorithms)} here."));

            // Its signature checked: the proof that whoever sent it holds the key.
            if (!IsSignedByItsKey(request, algorithm))
                return Task.FromResult(OCPIOperationResult.Failed("The signing request's signature is not by the key it carries."));

            var now        = TimeProvider.GetUtcNow();

            var subject    = new X509Name(
                                 [ X509Name.O,           X509Name.OU,  X509Name.CN        ],
                                 [ BusinessDetails.Name, "EV drivers", User.Id.ToString() ]
                             );

            var serial     = RandomNumberGenerator.GetBytes(16);
            serial[0]     &= 0x7F;

            var generator  = new X509V3CertificateGenerator();
            generator.SetSerialNumber          (new BigInteger(1, serial));
            generator.SetIssuerDN              (AccountCA.Certificate.SubjectDN);
            generator.SetSubjectDN             (subject);
            generator.SetNotBefore             (now.AddMinutes(-1).UtcDateTime);
            generator.SetNotAfter              (now.Add(AccountCertificateValidity).UtcDateTime);
            generator.SetSubjectPublicKeyInfo  (requestKey);
            generator.AddExtension             (X509Extensions.BasicConstraints,        true,  new BasicConstraints(false));
            generator.AddExtension             (X509Extensions.KeyUsage,                true,  new KeyUsage(KeyUsage.DigitalSignature));
            generator.AddExtension             (X509Extensions.SubjectKeyIdentifier,    false, X509ExtensionUtilities.CreateSubjectKeyIdentifier(requestKey));
            generator.AddExtension             (X509Extensions.AuthorityKeyIdentifier,  false, new AuthorityKeyIdentifier(AccountCA.SubjectKeyIdentifier));

            var der        = generator.Generate(AccountCA.SignatureFactory()).GetEncoded();
            var pem        = SigningKey.PEM("CERTIFICATE", der);

            var record     = new AccountCertificate(
                                 Convert.ToHexString(SHA256.HashData(der)),
                                 User.Id.ToString(),
                                 label,
                                 Convert.ToHexString(serial),
                                 now.AddMinutes(-1),
                                 now.Add(AccountCertificateValidity),
                                 now
                             );

            if (!AccountCertificates.TryAdd(record, pem, out var notKept))
            {
                Log.Error($"The account certificate for '{User.Id}' could not be kept, so it was not handed out: {notKept}", "tickets", "pki");
                return Task.FromResult(OCPIOperationResult.Failed("No account certificate was issued: this EMSP could not write it down. Ask its operator.", NotSaved: true));
            }

            Log.Notice($"An account certificate was issued to '{User.Id}'{(label is not null ? $" for the key '{label}'" : "")} of {algorithm.Name}, good until {record.NotAfter:yyyy-MM-dd}, fingerprint {record.Id}.", "tickets", "pki");

            var json = record.ToJSON(now);
            json["certificate"] = pem;

            return Task.FromResult(
                       OCPIOperationResult.Ok(
                           $"An account certificate was issued, good until {record.NotAfter:yyyy-MM-dd}.",
                           new JObject(
                               new JProperty("accountCertificate",  json),
                               new JProperty("certificate",         pem),
                               new JProperty("ca",                  AccountCA.CertificatePEM)
                           )
                       )
                   );

        }

        #endregion

        #region (private static) IsSignedByItsKey(Request, Algorithm)

        /// <summary>
        /// Whether a signing request is signed by the key it carries, with
        /// the algorithm of that key.
        /// </summary>
        private static Boolean IsSignedByItsKey(Pkcs10CertificationRequest  Request,
                                                COSEAlgorithm               Algorithm)
        {

            if (Algorithm.CompositeParameters is not null)
                return CompositeMLDsaX509.TryVerify(Request, out _);

            try
            {
                return Request.SignatureAlgorithm.Algorithm.Id == "1.2.840.10045.4.3.2" &&   // ecdsa-with-SHA256
                       Request.Verify();
            }
            catch (Exception)
            {
                return false;
            }

        }

        #endregion

        #region (private) TryAccountKeyOf(PEM, out Algorithm, out PublicKey)

        /// <summary>
        /// The algorithm and the public key of an account certificate, where
        /// it is a key of an algorithm this EMSP accepts.
        /// </summary>
        private Boolean TryAccountKeyOf(String                                                           PEM,
                                        out COSEAlgorithm                                                Algorithm,
                                        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Org.BouncyCastle.Crypto.AsymmetricKeyParameter?  PublicKey)
        {

            Algorithm  = default;
            PublicKey  = null;

            try
            {

                var certificate = new X509CertificateParser().ReadCertificate(SigningKey.FromPEM(PEM, "CERTIFICATE"));

                return certificate is not null &&
                       TicketAlgorithms.TryReadPublicKey(certificate.SubjectPublicKeyInfo, out Algorithm, out PublicKey) &&
                       SignatureAlgorithms.Contains(Algorithm);

            }
            catch (Exception)
            {
                return false;
            }

        }

        #endregion

        #region RevokeAccountCertificateAsync(Id, By)

        /// <summary>
        /// An account certificate taken back: no ticket is signed on its word
        /// from now on, nobody signs in with its key, and the tickets it asked
        /// for that are not over are taken back with it - they were made on
        /// the same phone, and a phone lost with its account key is lost with
        /// their keys, which a station offline believes by themselves.
        /// </summary>
        public async Task<OCPIOperationResult> RevokeAccountCertificateAsync(String  Id,
                                                                             IUser   By)
        {

            var now = TimeProvider.GetUtcNow();

            if (!AccountCertificates.TryRevoke(Id, By.Id.ToString(), now, out var revoked, out var error, out var notSaved))
            {

                if (notSaved)
                    Log.Error($"'{By.Id}' took the account certificate {Id} back, and that could not be written down, so it is still good: {error}", "tickets", "pki");

                return notSaved
                           ? OCPIOperationResult.Failed($"The account certificate {Id} was not taken back and is still good: this EMSP could not write that down.", NotSaved: true)
                           : OCPIOperationResult.Failed(error);

            }

            // The sign-ins made with its key end with it.
            var ended    = EndKeyLoginSessions(revoked.Id);

            // And the tickets it asked for.
            var tickets  = 0;

            foreach (var ticket in IssuedTickets.All.Where(ticket => String.Equals(ticket.AccountCertificate, revoked.Id, StringComparison.OrdinalIgnoreCase) && ticket.IsOpen(now)))
                if ((await RevokeTicketAsync(ticket.Id, By)).Success)
                    tickets++;

            Log.Notice($"'{By.Id}' took the account certificate {revoked.Id} of '{revoked.Owner}' back{(ended > 0 ? $"; {ended} session(s) signed in with its key ended" : "")}{(tickets > 0 ? $"; {tickets} ticket(s) it asked for taken back" : "")}.", "tickets", "pki");

            return OCPIOperationResult.Ok($"The account certificate was taken back; no ticket is signed on its word any more, nobody signs in with its key{(tickets > 0 ? $", and the {tickets} ticket(s) it asked for are taken back" : "")}.");

        }

        #endregion

        #region AccountCertificatesJSON(Owner, Everyone)

        /// <summary>
        /// The account certificates as the web interface reads them - one
        /// account's, or everybody's - with the account CA.
        /// </summary>
        public JObject AccountCertificatesJSON(String?  Owner,
                                               Boolean  Everyone)
        {

            var now           = TimeProvider.GetUtcNow();
            var certificates  = Everyone ? AccountCertificates.All : AccountCertificates.OfOwner(Owner ?? "");

            return new JObject(
                       new JProperty("everyone",      Everyone),
                       new JProperty("validityDays",  (Int32) AccountCertificateValidity.TotalDays),
                       new JProperty("algorithms",    new JArray(SignatureAlgorithms.Select(algorithm => algorithm.Name))),
                       new JProperty("ca",            OwnKeyJSON(AccountCA)),
                       new JProperty("certificates",  new JArray(certificates.Select(certificate => {
                           var json = certificate.ToJSON(now);
                           if (AccountCertificates.TryReadPEM(certificate, out var pem))
                               json["certificate"] = pem;
                           return json;
                       })))
                   );

        }

        #endregion


        #region IssueTicketAsync(User, Request)

        /// <summary>
        /// A charging ticket a driver's browser wrote and signed twice, checked
        /// and signed by this EMSP - the account's signature taken off.
        /// </summary>
        /// <param name="User">Who asks: the account whose key signed it.</param>
        /// <param name="Request">The COSE_Sign, as CBOR.</param>
        public Task<OCPIOperationResult> IssueTicketAsync(IUser   User,
                                                          Byte[]  Request)
        {

            var now = TimeProvider.GetUtcNow();

            if (WhyNotActive(User.Id.ToString()) is String notActive)
                return Refused(notActive);

            #region What it is

            if (!COSESign.TryParse(Request, out var message, out var error))
                return Refused($"It is no COSE_Sign: {error}");

            if (message.Payload is null)
                return Refused("A ticket carries its payload: it is not detached.");

            if (!ChargingTicket.TryDecode(message.Payload, out var ticket, out error))
                return Refused(error);

            if (ticket.EMSP != TicketParty)
                return Refused($"The ticket is for '{ticket.EMSP}', and this EMSP is {TicketParty}.");

            if (ticket.NotAfter <= ticket.NotBefore)
                return Refused("The ticket ends before it begins.");

            if (ticket.NotAfter <= now)
                return Refused("The ticket is over already.");

            if (ticket.NotBefore < EarliestTicketStart(now))
                return Refused($"The ticket begins in the past: at the start of this day (UTC) at the earliest, {EarliestTicketStart(now):yyyy-MM-dd HH:mm} UTC. Is the clock of the device that made it behind?");

            if (ticket.NotAfter - ticket.NotBefore > MaxTicketValidity)
                return Refused($"A ticket is good for {MaxTicketValidity.TotalDays:0} days at the most.");

            if (ticket.NotBefore > now + MaxTicketValidity)
                return Refused($"A ticket begins within {MaxTicketValidity.TotalDays:0} days.");

            if (IssuedTickets.Contains(ticket.IdText))
                return Refused($"A ticket {ticket.IdText} was signed before: every ticket has an id of its own.");

            if (ticket.Version == ChargingTicket.FirstVersion && !AcceptTicketsV1)
                return Refused($"This EMSP signs charging tickets of version {ChargingTicket.FirstVersion + 1} and later alone, and this one is of version {ticket.Version}.");

            if (TicketAlgorithms.OfCOSEKey(ticket.Key) is not COSEAlgorithm ticketAlgorithm || !SignatureAlgorithms.Contains(ticketAlgorithm))
                return Refused($"A ticket's key is a key of {TicketAlgorithms.Names(SignatureAlgorithms)} here.");

            #endregion

            #region Where it may be used, as this account's tickets have to say

            var required = TicketConditionsOf(User.Id.ToString());

            if (!required.IsEmpty && (ticket.Conditions ?? new TicketConditions()).WhyNotWithin(required) is String notWithin)
                return Refused(notWithin);

            #endregion

            #region Within the limits of this account

            if (WhyBeyondLimits(User.Id.ToString(), ticket, now) is String beyond)
                return Refused(beyond);

            #endregion

            #region Who signed it

            if (message.Signatures.Count != 2)
                return Refused("A ticket comes signed twice: with its own key, and with one of the account's keys.");

            var own        = message.Signatures.FirstOrDefault(signature => ChargingTicket.KeyIdOf(signature)?.SequenceEqual(ChargingTicket.TicketKeyId) == true);
            var account    = message.Signatures.FirstOrDefault(signature => signature != own);

            if (own is null || account is null)
                return Refused("A ticket comes signed twice: with its own key (kid \"ticket\"), and with one of the account's keys (kid: the SHA-256 of its certificate).");

            if (!ChargingTicket.Verifies(ticket.Key.ToPublicKey(), message, own, ticketAlgorithm))
                return Refused("The ticket's own signature is not by its key.");

            var accountId  = ChargingTicket.KeyIdOf(account);

            if (accountId is not { Length: 32 } || !AccountCertificates.TryGet(Convert.ToHexString(accountId), out var certificate) ||
                !String.Equals(certificate.Owner, User.Id.ToString(), StringComparison.OrdinalIgnoreCase))
                return Refused("The ticket is not signed by a key of yours: the second signature names no account certificate of this account.");

            if (!certificate.IsValid(now))
                return Refused($"The account certificate it is signed with is {certificate.Status(now)}.");

            if (!AccountCertificates.TryReadPEM(certificate, out var pem))
                return Refused("The account certificate it is signed with could not be read. Ask the operator of this EMSP.");

            if (!TryAccountKeyOf(pem, out var accountAlgorithm, out var accountKey))
                return Refused($"The account certificate it is signed with is of a key that is no longer accepted here: of {TicketAlgorithms.Names(SignatureAlgorithms)} alone. Make a new account key.");

            if (!ChargingTicket.Verifies(accountKey, message, account, accountAlgorithm))
                return Refused("The account's signature is not by the key of the account certificate it names.");

            #endregion

            #region Signed, the account's signature taken off

            // Unprotected headers are nothing anybody signed, and are left out.
            var issued   = new COSESign(
                               message.ProtectedHeaderBytes,
                               null,
                               message.Payload,
                               [ new COSESignature(own.ProtectedHeaderBytes, null, own.Signature) ]
                           ).AddSignature(TicketIssuer.COSEKey, ChargingTicket.SignatureHeader(TicketIssuer.Algorithm, TicketIssuer.KeyId));

            var record   = new IssuedTicket(
                               ticket.IdText,
                               User.Id.ToString(),
                               certificate.Id,
                               ticket.NotBefore,
                               ticket.NotAfter,
                               ticket.MaxKW,
                               ticket.MaxMinutes,
                               ticket.MaxKWh,
                               now,
                               Conditions: ticket.Conditions
                           );

            if (!IssuedTickets.TryAdd(record, out error, out var notSaved))
            {
                if (notSaved)
                    Log.Error($"A charging ticket for '{User.Id}' could not be written down, so it was not signed: {error}", "tickets");
                return Task.FromResult(OCPIOperationResult.Failed(notSaved ? "No ticket was signed: this EMSP could not write it down. Ask its operator." : error, notSaved));
            }

            Log.Notice($"A charging ticket was signed for '{User.Id}', good from {ticket.NotBefore:yyyy-MM-dd HH:mm} until {ticket.NotAfter:yyyy-MM-dd HH:mm} UTC.", "tickets");

            if (ticket.Version == ChargingTicket.FirstVersion)
                Log.Warning($"The charging ticket {ticket.IdText} of '{User.Id}' was asked for in version {ticket.Version}: the app that asked writes version {ChargingTicket.LatestVersion} soon, or its tickets are refused once contracts.acceptTicketsV1 is off.", "tickets");

            var bytes    = issued.ToByteArray();

            return Task.FromResult(
                       OCPIOperationResult.Ok(
                           "The ticket was signed.",
                           new JObject(
                               new JProperty("ticket",   Convert.ToBase64String(bytes)),
                               new JProperty("record",   record.ToJSON(now)),
                               new JProperty("issuer",   TicketIssuer.Fingerprint)
                           )
                       )
                   );

            #endregion

            Task<OCPIOperationResult> Refused(String Why)
            {
                Log.Info($"'{User.Id}' asked for a charging ticket and was refused: {Why}", "tickets");
                return Task.FromResult(OCPIOperationResult.Failed(Why));
            }

        }

        #endregion

        #region WhyBeyondLimits(Owner, Ticket, Now)

        /// <summary>
        /// Why a ticket promises more than this account may be promised - or
        /// null, where it does not. A limit that applies has to be named in
        /// the ticket, no higher: a ticket that names none would promise
        /// everything.
        /// </summary>
        public String? WhyBeyondLimits(String          Owner,
                                       ChargingTicket  Ticket,
                                       DateTimeOffset  Now)
        {

            var limits  = TicketLimitsOf(Owner);
            var problems = new List<String>();

            if (limits.MaxKW is Decimal kW && (Ticket.MaxKW is not Decimal ticketKW || ticketKW > kW))
                problems.Add($"{kW} kW at the most");

            if (limits.MaxKWh is Decimal kWh && (Ticket.MaxKWh is not Decimal ticketKWh || ticketKWh > kWh))
                problems.Add($"{kWh} kWh at the most");

            if (limits.MaxMinutes is UInt32 minutes && (Ticket.MaxMinutes is not UInt32 ticketMinutes || ticketMinutes > minutes))
                problems.Add($"{minutes} minutes at the most");

            if (limits.MaxValidityDays is UInt32 days && Ticket.NotAfter - Ticket.NotBefore > TimeSpan.FromDays(days))
                problems.Add($"good for {days} day(s) at the most");

            if (problems.Count > 0)
                return $"A ticket of yours promises {String.Join(", ", problems)}.";

            if (limits.MaxOpenTickets is UInt32 open && IssuedTickets.OfOwner(Owner).Count(issued => issued.IsOpen(Now)) >= open)
                return $"You hold {open} ticket(s) that are not over, and that is as many as you may: take one back, or wait until one is over.";

            return null;

        }

        #endregion

        #region RevokeTicketAsync(Id, By)

        /// <summary>
        /// A charging ticket taken back: no start is made with it from now on,
        /// the tokens of the starts made with it are blocked, and it is on the
        /// list of the tickets taken back that a charge point operator reads.
        /// </summary>
        public Task<OCPIOperationResult> RevokeTicketAsync(String  Id,
                                                           IUser   By)

            => RevokeTicketAsync(Id, By.Id.ToString());

        /// <summary>
        /// The same, taken back by the given user's id - or by this EMSP
        /// itself, saying why: "doubleUse".
        /// </summary>
        public async Task<OCPIOperationResult> RevokeTicketAsync(String  Id,
                                                                 String  By)
        {

            var now = TimeProvider.GetUtcNow();

            if (!IssuedTickets.TryRevoke(Id, By, now, out var revoked, out var error, out var notSaved))
            {

                if (notSaved)
                    Log.Error($"'{By}' took the ticket {Id} back, and that could not be written down, so it is still good: {error}", "tickets");

                return notSaved
                           ? OCPIOperationResult.Failed($"The ticket {Id} was not taken back and is still good: this EMSP could not write that down.", NotSaved: true)
                           : OCPIOperationResult.Failed(error);

            }

            // A station offline learns it from the next status list.
            TicketStatusChanged();

            var ended = 0;

            foreach (var start in TicketStarts.All.Where(start => String.Equals(start.TicketId, revoked.Id, StringComparison.OrdinalIgnoreCase) && !start.IsOver))
            {
                await EndTicketStartAsync(start, "ended", now);
                ended++;
            }

            Log.Notice($"'{By}' took the ticket {revoked.Id} of '{revoked.Owner}' back{(ended > 0 ? $"; the token(s) of {ended} start(s) with it are blocked" : "")}.", "tickets");

            return OCPIOperationResult.Ok("The ticket was taken back: no start is made with it any more.");

        }

        #endregion

        #region RevokedTicketsJSON()

        /// <summary>
        /// The tickets taken back that are not over yet - what a charge point
        /// operator, or a station that decides on a ticket by itself, needs to
        /// refuse them: their ids, and until when each would have been good.
        /// </summary>
        public JObject RevokedTicketsJSON()
        {

            var now = TimeProvider.GetUtcNow();

            return new JObject(
                       new JProperty("issuer",   TicketIssuer.Fingerprint),
                       new JProperty("party",    TicketParty),
                       new JProperty("created",  now.ToString("o")),
                       new JProperty("revoked",  new JArray(
                           IssuedTickets.All.
                                         Where  (ticket => ticket.IsRevoked && ticket.NotAfter > now).
                                         OrderBy(ticket => ticket.RevokedAt).
                                         Select (ticket => new JObject(
                                                               new JProperty("id",         ticket.Id),
                                                               new JProperty("revokedAt",  ticket.RevokedAt!.Value.ToString("o")),
                                                               new JProperty("notAfter",   ticket.NotAfter.ToString("o"))
                                                           ))
                       ))
                   );

        }

        #endregion

        #region TicketsJSON(Owner, Everyone)

        /// <summary>
        /// The charging tickets as the web interface reads them - one
        /// account's, or everybody's - with the ticket issuer a CPO believes
        /// them by.
        /// </summary>
        public JObject TicketsJSON(String?  Owner,
                                   Boolean  Everyone)
        {

            var now      = TimeProvider.GetUtcNow();
            var tickets  = Everyone ? IssuedTickets.All : IssuedTickets.OfOwner(Owner ?? "");

            return new JObject(
                       new JProperty("everyone",         Everyone),
                       new JProperty("party",            TicketParty),
                       new JProperty("maxValidityDays",  (Int32) MaxTicketValidity.TotalDays),
                       new JProperty("algorithms",       new JArray(SignatureAlgorithms.Select(algorithm => algorithm.Name))),
                       new JProperty("account",          OwnAccountJSON(Owner ?? "")),
                       new JProperty("offline",          OfflineTicketsJSON(Owner ?? "")),
                       new JProperty("issuer",           OwnKeyJSON(TicketIssuer)),
                       new JProperty("tickets",          new JArray(tickets.Select(ticket => ticket.ToJSON(now))))
                   );

        }

        #endregion


        #region (private static) OwnKeyJSON(Key)

        private static JObject OwnKeyJSON(SigningKey Key)

            => new (
                   new JProperty("subject",      Key.Subject),
                   new JProperty("algorithm",    Key.Algorithm.Name),
                   new JProperty("fingerprint",  Key.Fingerprint),
                   new JProperty("notAfter",     Key.NotAfter.ToString("o")),
                   new JProperty("pem",          Key.CertificatePEM),
                   new JProperty("file",         Key.CertificatePath)
               );

        #endregion

    }

}
