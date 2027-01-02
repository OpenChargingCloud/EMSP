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

using System.Collections.Concurrent;
using System.Security.Cryptography;

using Newtonsoft.Json.Linq;

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.Hermod;
using org.GraphDefined.Vanaheimr.Hermod.HTTP;

using cloud.charging.open.EMSP.Tickets;

using cloud.charging.open.protocols.WWCP.Node.Logging;
using org.GraphDefined.Vanaheimr.COSE;
using org.GraphDefined.Vanaheimr.MetrologicalCBOR;

#endregion

namespace cloud.charging.open.EMSP
{

    /// <summary>
    /// What a sign-in with an account key came to: the account and its new
    /// session, or why there is none.
    /// </summary>
    /// <param name="User">The account signed in, its sign-in noted.</param>
    /// <param name="Session">The session made for it, its token with it.</param>
    /// <param name="Error">Why nobody was signed in.</param>
    /// <param name="StatusCode">The HTTP status of the refusal.</param>
    public sealed record KeyLoginResult(IUser?          User,
                                        Session?        Session,
                                        String?         Error,
                                        HTTPStatusCode  StatusCode)
    {

        public Boolean Success
            => User is not null && Session is not null;

        public static KeyLoginResult Refused(String Error, HTTPStatusCode? StatusCode = null)
            => new (null, null, Error, StatusCode ?? HTTPStatusCode.Unauthorized);

    }


    /// <summary>
    /// A sign-in without a password: with one of the account's keys - the
    /// keys its account certificates certify - in answer to a challenge.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The browser or the app asks for a challenge (POST
    /// /api/v1/auth/key/challenge): 32 random bytes, good once and for a
    /// minute. It signs a COSE_Sign whose body's protected header says
    /// "application/key-login+cbor", with one signature by the account key
    /// - its kid the SHA-256 of the account certificate, its alg the
    /// algorithm of the key - over the CBOR map
    /// </para>
    /// <code>
    /// { "typ": "KeyLogin", "v": 1, "emsp": "DE*GDF",
    ///   "challenge": h'32 bytes', "at": 1791560000 }
    /// </code>
    /// <para>
    /// and sends it (POST /api/v1/auth/key/login). This EMSP takes the
    /// challenge - a second login with it finds none - checks that the
    /// certificate is valid, of an algorithm it accepts, and the signature
    /// that certificate's key's, and signs the account in as the password
    /// does: a session of the HTTPExt API and its two cookies.
    /// </para>
    /// <para>
    /// The sessions a key opened end when its certificate is taken back.
    /// </para>
    /// </remarks>
    public partial class EMSP
    {

        #region Data

        public const String  KeyLoginType                = "KeyLogin";
        public const Int32   KeyLoginVersion             = 1;
        public const String  KeyLoginContentType         = "application/key-login+cbor";

        /// <summary>How long a challenge is good for: a minute.</summary>
        public static readonly TimeSpan  KeyLoginChallengeLifetime  = TimeSpan.FromSeconds(60);

        /// <summary>The most challenges waiting at once: beyond that, nobody gets one until some are used or over.</summary>
        public const Int32   MaxOpenKeyLoginChallenges   = 10_000;

        private readonly ConcurrentDictionary<String, DateTimeOffset>            keyLoginChallenges  = new ();
        private readonly ConcurrentDictionary<String, ConcurrentBag<String>>     keyLoginSessions    = new (StringComparer.OrdinalIgnoreCase);

        private readonly InMemoryTokenBucketRateLimiter keyLoginRateLimiter = new (
                                                                                  Capacity:        10,
                                                                                  RefillPeriod:    TimeSpan.FromMinutes(1),
                                                                                  MaximumBuckets:  10_000,
                                                                                  BucketLifetime:  TimeSpan.FromMinutes(10)
                                                                              );

        #endregion


        #region NewKeyLoginChallenge(Client, out Refusal)

        /// <summary>
        /// A challenge to sign in with an account key, or why there is none:
        /// too many asked for from the same address, or too many waiting.
        /// </summary>
        /// <param name="Client">Who asks: the address the request came from.</param>
        public JObject? NewKeyLoginChallenge(String       Client,
                                             out String?  Refusal)
        {

            var now = TimeProvider.GetUtcNow();

            if (!keyLoginRateLimiter.TryAcquire(Client, now).Allowed)
            {
                Refusal = "Too many key sign-ins from here: wait a minute.";
                return null;
            }

            foreach (var (challenge, expires) in keyLoginChallenges)
                if (expires <= now)
                    keyLoginChallenges.TryRemove(challenge, out _);

            if (keyLoginChallenges.Count >= MaxOpenKeyLoginChallenges)
            {
                Refusal = "Too many key sign-ins at once: wait a minute.";
                return null;
            }

            var bytes    = RandomNumberGenerator.GetBytes(32);
            var expiry   = now + KeyLoginChallengeLifetime;

            keyLoginChallenges[Convert.ToHexString(bytes)] = expiry;

            Refusal = null;

            return new JObject(
                       new JProperty("challenge",   Convert.ToBase64String(bytes)),
                       new JProperty("expires",     expiry.ToString("o")),
                       new JProperty("emsp",        TicketParty),
                       new JProperty("algorithms",  new JArray(SignatureAlgorithms.Select(algorithm => algorithm.Name)))
                   );

        }

        #endregion

        #region KeyLoginAsync(Request, Client, EventTrackingId = null)

        /// <summary>
        /// A sign-in with an account key: the signed answer to a challenge
        /// checked, and the account signed in.
        /// </summary>
        /// <param name="Request">The COSE_Sign, as CBOR.</param>
        /// <param name="Client">Who asks: the address the request came from.</param>
        /// <param name="EventTrackingId">An optional event tracking identification.</param>
        public async Task<KeyLoginResult> KeyLoginAsync(Byte[]             Request,
                                                        String             Client,
                                                        EventTracking_Id?  EventTrackingId   = null)
        {

            var now = TimeProvider.GetUtcNow();

            if (!keyLoginRateLimiter.TryAcquire(Client, now).Allowed)
                return KeyLoginResult.Refused("Too many key sign-ins from here: wait a minute.", HTTPStatusCode.TooManyRequests);

            #region What it says

            if (!COSESign.TryParse(Request, out var message, out var error) || message.Payload is null)
                return Refused($"It is no COSE_Sign with its payload{(error is not null ? $": {error}" : ".")}", HTTPStatusCode.BadRequest);

            if (message.ProtectedHeader.ContentType?.TryGetText(out var contentType) != true || contentType != KeyLoginContentType)
                return Refused($"The body's protected header of a key sign-in says it is \"{KeyLoginContentType}\".", HTTPStatusCode.BadRequest);

            String?  type      = null;
            Int64?   version   = null;
            String?  emsp      = null;
            Byte[]?  challenge = null;
            Int64?   at        = null;

            try
            {
                foreach (var (name, value) in CBORValue.Parse(message.Payload).AsMap())
                {
                    switch (name.TryGetText(out var text) ? text : null)
                    {
                        case "typ":        type       = value.AsText();   break;
                        case "v":          version    = value.AsInt64();  break;
                        case "emsp":       emsp       = value.AsText();   break;
                        case "challenge":  challenge  = value.AsBytes();  break;
                        case "at":         at         = value.AsInt64();  break;
                    }
                }
            }
            catch (Exception e) when (e is CBORException or InvalidOperationException or FormatException or OverflowException or ArgumentOutOfRangeException)
            {
                return Refused($"It is no key sign-in: {e.Message}", HTTPStatusCode.BadRequest);
            }

            if (type != KeyLoginType || version != KeyLoginVersion)
                return Refused($"It is no {KeyLoginType} of version {KeyLoginVersion}.", HTTPStatusCode.BadRequest);

            if (emsp != TicketParty)
                return Refused($"The sign-in is for '{emsp}', and this EMSP is {TicketParty}.");

            if (challenge is not { Length: 32 })
                return Refused("A key sign-in answers a challenge of 32 bytes.", HTTPStatusCode.BadRequest);

            if (at is null || Math.Abs((now - DateTimeOffset.FromUnixTimeSeconds(at.Value)).TotalMinutes) > TicketClockSkew.TotalMinutes)
                return Refused($"A key sign-in says when it was made, in \"at\", within {TicketClockSkew.TotalMinutes:0} minutes of now.");

            // Taken before anything else is checked: a challenge answers once,
            // whatever became of the answer.
            if (!keyLoginChallenges.TryRemove(Convert.ToHexString(challenge), out var expires) || expires <= now)
                return Refused("The challenge is unknown, used or over: ask for another one.");

            #endregion

            #region Whose key signed it

            if (message.Signatures.Count != 1)
                return Refused("A key sign-in is signed once, by an account key.", HTTPStatusCode.BadRequest);

            var signature   = message.Signatures[0];
            var keyId       = ChargingTicket.KeyIdOf(signature);

            if (keyId is not { Length: 32 } || !AccountCertificates.TryGet(Convert.ToHexString(keyId), out var certificate))
                return Refused("The sign-in names no account certificate of this EMSP.");

            if (!certificate.IsValid(now))
                return Refused($"The account certificate it is signed with is {certificate.Status(now)}.");

            if (!AccountCertificates.TryReadPEM(certificate, out var pem))
                return Refused("The account certificate it is signed with could not be read. Ask the operator of this EMSP.", HTTPStatusCode.InternalServerError);

            if (!TryAccountKeyOf(pem, out var algorithm, out var publicKey))
                return Refused($"The account certificate it is signed with is of a key that is no longer accepted here: of {TicketAlgorithms.Names(SignatureAlgorithms)} alone. Make a new account key.");

            if (!ChargingTicket.Verifies(publicKey, message, signature, algorithm))
                return Refused("The signature is not by the key of the account certificate it names.");

            if (!User_Id.TryParse(certificate.Owner, out var userId) || !ExtAPI.TryGetUser(userId, out var user) || user is null)
                return Refused("The account of the certificate is not there any more.");

            if (!HTTPExtAPI.CanAuthenticate(user))
                return Refused("This account has been disabled.", HTTPStatusCode.Forbidden);

            #endregion

            #region Signed in

            var result   = await ExtAPI.UpdateUser(
                                     user,
                                     builder => builder.LastLoginAt = now,
                                     SkipUserUpdatedNotifications:  true,
                                     EventTrackingId:               EventTrackingId
                                 );

            if (ExtAPI.TryGetUser(user.Id, out var updated) && updated is not null)
                user = updated;

            var session  = ExtAPI.Sessions.Create(user.Id);

            keyLoginSessions.GetOrAdd(certificate.Id, _ => []).Add(session.Token.ToString());

            Log.Notice($"'{user.Id}' signed in with the account key {certificate.Id}{(certificate.Label is not null ? $" ('{certificate.Label}')" : "")} of {algorithm.Name}, from {Client}.", "web", "auth", "tickets");

            return new KeyLoginResult(user, session, null, HTTPStatusCode.OK);

            #endregion

            KeyLoginResult Refused(String Why, HTTPStatusCode? StatusCode = null)
            {
                Log.Info($"A key sign-in from {Client} was refused: {Why}", "web", "auth", "tickets");
                return KeyLoginResult.Refused(Why, StatusCode);
            }

        }

        #endregion

        #region (private) EndKeyLoginSessions(CertificateId)

        /// <summary>
        /// The sessions an account key opened, ended: its certificate was
        /// taken back. How many of them were still open.
        /// </summary>
        private Int32 EndKeyLoginSessions(String CertificateId)
        {

            if (!keyLoginSessions.TryRemove(CertificateId, out var tokens))
                return 0;

            var ended = 0;

            foreach (var token in tokens)
                if (SecurityToken_Id.TryParse(token, out var securityToken) && ExtAPI.Sessions.Remove(securityToken))
                    ended++;

            return ended;

        }

        #endregion

    }

}
