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

using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

using Newtonsoft.Json.Linq;

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.Hermod.HTTP;

using cloud.charging.open.protocols.OCPI;

using cloud.charging.open.EMSP.OCPI;
using cloud.charging.open.EMSP.Tickets;
using org.GraphDefined.Vanaheimr.COSE;

#endregion

namespace cloud.charging.open.EMSP
{

    #region TicketRefusal / TicketCommandResult

    /// <summary>
    /// Why a start or a stop with a charging ticket did not go on: what was
    /// asked was wrong, it does not fit what this EMSP knows, the charge
    /// point operator did not accept it, or what this EMSP keeps of it could
    /// not be written.
    /// </summary>
    public enum TicketRefusal
    {
        None,
        Request,
        Conflict,
        Partner,
        NotSaved
    }

    /// <summary>
    /// How a start or a stop with a charging ticket went.
    /// </summary>
    public sealed record TicketCommandResult(Boolean        Success,
                                             String         Message,
                                             JObject?       Data      = null,
                                             TicketRefusal  Refusal   = TicketRefusal.None)
    {

        public static TicketCommandResult Ok    (String Message, JObject Data)
            => new (true,  Message, Data);

        public static TicketCommandResult Failed(String Message, TicketRefusal Refusal)
            => new (false, Message, null, Refusal);

    }

    #endregion


    /// <summary>
    /// Starts and stops with a charging ticket: what the holder of a ticket
    /// signed, countersigned by this EMSP and sent to the charge point
    /// operator as OCPI START_SESSION and STOP_SESSION.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A start request names the ticket, the EVSE, when it was made and a
    /// nonce, and is signed by the ticket's key alone; the ticket comes with
    /// it, as this EMSP issued it - this EMSP keeps no ticket's bytes, only
    /// whose it is. This EMSP checks both, makes a token of this start alone
    /// and an authorization reference, and adds its own signature with the
    /// two and the time in its protected header. The command carries the
    /// token - APP_USER, whitelist NEVER, uid and contract id the token
    /// itself, nothing of the account - and, beside what OCPI knows, the
    /// ticket and the countersigned start request. Only where the CPO
    /// answers ACCEPTED is the countersigned request handed back.
    /// </para>
    /// <para>
    /// The token is one of this EMSP's tokens from then on, good while the
    /// ticket is and until the session is over: blocked when the holder
    /// stops it, when the CPO reports it COMPLETED, or when the ticket runs
    /// out. And good at the EVSE of its start alone, for the CPO it went to:
    /// a real-time authorisation of it anywhere else, or that says nothing
    /// of where, is answered NOT_ALLOWED (<see cref="AuthorizeTicketStart"/>,
    /// through the library's OnLocalTokenAuthorization).
    /// </para>
    /// <para>
    /// A stop request names the start by the SHA-256 of its countersigned
    /// bytes, and is countersigned with the token and the authorization
    /// reference of that start.
    /// </para>
    /// </remarks>
    public partial class EMSP
    {

        #region Data

        /// <summary>How often the starts are looked at, to block the tokens of those that are over.</summary>
        public static readonly TimeSpan  TicketStartSweep  = TimeSpan.FromMinutes(1);

        private ITimer?  ticketStartSweeper;

        #endregion

        #region Properties

        /// <summary>Every start with a charging ticket this EMSP countersigned.</summary>
        public TicketStartRegistry  TicketStarts  { get; private set; } = default!;

        #endregion


        #region (private) BuildTicketStarts()

        /// <summary>
        /// The registry of the starts with charging tickets, read below
        /// "pki/tickets", and what blocks the tokens of those that are over.
        /// </summary>
        private void BuildTicketStarts()
        {

            TicketStarts        = new TicketStartRegistry(Path.Combine(PKIDirectory, TicketsDirectoryName, "starts"));

            ticketStartSweeper  = TimeProvider.CreateTimer(
                                      _ => _ = SweepTicketStartsAsync(),
                                      null,
                                      TicketStartSweep,
                                      TicketStartSweep
                                  );

        }

        #endregion


        #region StartWithTicketAsync(User, TicketId, Ticket, Request)

        /// <summary>
        /// A start request of the holder of a charging ticket: checked,
        /// countersigned with a token of this start alone, and sent to the CPO
        /// of its EVSE as OCPI START_SESSION.
        /// </summary>
        /// <param name="User">Who asks: the account the ticket was issued to.</param>
        /// <param name="TicketId">The ticket's id, as the route names it.</param>
        /// <param name="Ticket">The ticket, as this EMSP issued it.</param>
        /// <param name="Request">The start request, a COSE_Sign signed by the ticket's key.</param>
        public async Task<TicketCommandResult> StartWithTicketAsync(IUser   User,
                                                                    String  TicketId,
                                                                    Byte[]  Ticket,
                                                                    Byte[]  Request)
        {

            var now = TimeProvider.GetUtcNow();

            #region The ticket, and the request

            if (WhyNotActive(User.Id.ToString()) is String notActive)
                return Refused(notActive, TicketRefusal.Conflict);

            if (!TryTicketOf(User.Id.ToString(), TicketId, Ticket, now, out var ticket, out var error))
                return Refused(error);

            if (IssuedTickets.TryGet(ticket.IdText, out var issuedTicket) && issuedTicket.IsRevoked)
                return Refused($"The ticket '{TicketId}' was taken back: no start is made with it.", TicketRefusal.Conflict);

            if (!TicketRequest.TryParse(Request, TicketRequest.StartType, out var start, out error))
                return Refused(error);

            if (!TryCheckRequest(start, Ticket, ticket, now, out error))
                return Refused(error);

            #endregion

            #region The EVSE, at a partner a start can go to

            var places = OCPIVersions.Reverse().
                                      Select(version => version.TryFindEVSE(start.EVSE!, out var place) ? place : null).
                                      OfType<EVSEPlace>().
                                      ToArray();

            if (places.Length == 0)
                return Refused($"This EMSP knows no EVSE '{start.EVSE}' at any of its roaming partners.", TicketRefusal.Conflict);

            var at = places.FirstOrDefault(place => place.Version.CarriesTicketStarts);

            if (at is null)
                return Refused($"A start with a charging ticket needs OCPI 2.2.1 or later, and the EVSE '{start.EVSE}' is at '{places[0].Partner}', a roaming partner on OCPI {places[0].Version.Label}.", TicketRefusal.Conflict);

            // Where the ticket says it may be used: each condition holds at this
            // EVSE, or nothing is started - what can not be told does not hold.
            if (ticket.Conditions is { IsEmpty: false } conditions &&
                conditions.WhyNotHeldAt(at.Country, at.CPO, at.EVSEId, at.PowerTypes ?? []) is String notHeld)
                return Refused(notHeld, TicketRefusal.Conflict);

            #endregion

            if (!TicketStarts.TryTakeNonce(start.NonceText, start.At, now, out error, out var notSaved))
                return notSaved
                           ? NotKept(error)
                           : Refused(error);

            #region Countersigned, with a token and a reference of this start alone

            var token          = "T-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(8));
            var authRef        = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            var commandId      = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            var countersigned  = start.Countersign(TicketIssuer, token, authRef, now);

            var record         = new TicketStart(
                                     token,
                                     authRef,
                                     User.Id.ToString(),
                                     ticket.IdText,
                                     ticket.NotAfter,
                                     TicketRequest.Digest(countersigned),
                                     at.Version.Label,
                                     at.Partner.ToString(),
                                     at.Location,
                                     at.EVSEUId,
                                     now,
                                     "sent",
                                     null,
                                     EVSEId:        start.EVSE,
                                     StartCommand:  commandId
                                 );

            // A ticket allowed at a station is good for that charge alone.
            lock (ticketUseLock)
            {

                if (IsStartedAtAStation(ticket.IdText))
                    return Refused($"The ticket '{TicketId}' was started on at a station already: one ticket, one charge.", TicketRefusal.Conflict);

                if (!TicketStarts.TrySet(record, out error))
                    return NotKept(error);

            }

            var tokenId        = Token_Id.Parse(token);

            if (await at.Version.AddToken(new TokenSpec(tokenId, TokenType.APP_USER, token, BusinessDetails.Name, true, WhitelistType.NEVER, null, null)) is String notIssued)
            {
                await EndTicketStartAsync(record, "refused", now);
                return NotKept($"The token of the start could not be issued: {notIssued}");
            }

            #endregion

            #region OCPI START_SESSION

            var answer = await at.Version.StartSession(
                                   at,
                                   tokenId,
                                   authRef,
                                   commandId,
                                   new JObject(
                                       new JProperty("charging_ticket",  Convert.ToBase64String(Ticket)),
                                       new JProperty("start_request",    Convert.ToBase64String(countersigned))
                                   )
                               );

            if (!answer.Accepted)
            {
                await EndTicketStartAsync(record, "refused", now);
                Log.Warning($"A start with the charging ticket {ticket.IdText} of '{User.Id}' at '{at.EVSEId}' was not accepted: {answer.Message}", "tickets", "ocpi");
                return TicketCommandResult.Failed($"Nothing was started: {answer.Message}", TicketRefusal.Partner);
            }

            // As it is now: a CommandResult may have come, and been taken, since.
            var accepted = TicketStarts.TryGet(token, out var current) ? current : record;

            if (!accepted.IsOver && !TicketStarts.TrySet(accepted with { State = "started" }, out error))
                Log.Error($"The start {token} was accepted, and that could not be written down: {error}", "tickets", "files");

            Log.Notice($"'{at.Partner}' accepted the start with the charging ticket {ticket.IdText} of '{User.Id}' at '{at.EVSEId}', as {token}.", "tickets", "ocpi");

            #endregion

            return TicketCommandResult.Ok(
                       "Countersigned, and sent to the charge point operator, who accepted it.",
                       new JObject(
                           new JProperty("request",  Convert.ToBase64String(countersigned)),
                           new JProperty("token",    token),
                           new JProperty("authRef",  authRef)
                       )
                   );

            TicketCommandResult Refused(String Why, TicketRefusal Refusal = TicketRefusal.Request)
            {
                Log.Info($"'{User.Id}' asked to start with the charging ticket {TicketId} and was refused: {Why}", "tickets");
                return TicketCommandResult.Failed(Why, Refusal);
            }

            TicketCommandResult NotKept(String Why)
            {
                Log.Error($"'{User.Id}' asked to start with the charging ticket {TicketId}, and nothing was started: {Why}", "tickets", "files");
                return TicketCommandResult.Failed("Nothing was started: this EMSP could not write down what it needs to. Ask its operator.", TicketRefusal.NotSaved);
            }

        }

        #endregion

        #region StopWithTicketAsync(User, TicketId, Ticket, Start, Request)

        /// <summary>
        /// A stop request of the holder of a charging ticket: checked,
        /// countersigned with the token and the reference of its start, and
        /// sent to the CPO as OCPI STOP_SESSION.
        /// </summary>
        /// <param name="User">Who asks: the account the ticket was issued to.</param>
        /// <param name="TicketId">The ticket's id, as the route names it.</param>
        /// <param name="Ticket">The ticket, as this EMSP issued it.</param>
        /// <param name="Start">The start request, as this EMSP countersigned it.</param>
        /// <param name="Request">The stop request, a COSE_Sign signed by the ticket's key.</param>
        public async Task<TicketCommandResult> StopWithTicketAsync(IUser   User,
                                                                   String  TicketId,
                                                                   Byte[]  Ticket,
                                                                   Byte[]  Start,
                                                                   Byte[]  Request)
        {

            var now = TimeProvider.GetUtcNow();

            #region The ticket, the start, and the request

            if (!TryTicketOf(User.Id.ToString(), TicketId, Ticket, now, out var ticket, out var error))
                return Refused(error);

            if (!TicketStarts.TryGetByStart(TicketRequest.Digest(Start), out var record) ||
                !String.Equals(record.Owner, User.Id.ToString(), StringComparison.OrdinalIgnoreCase) ||
                record.TicketId != ticket.IdText)
                return Refused("This EMSP countersigned no such start of yours with this ticket.");

            if (record.IsOver)
                return Refused(record.State == "refused"
                                   ? $"The start {record.Token} was never accepted."
                                   : $"The session of {record.Token} is over already.",
                               TicketRefusal.Conflict);

            if (!TicketRequest.TryParse(Request, TicketRequest.StopType, out var stop, out error))
                return Refused(error);

            if (!stop.Start!.AsSpan().SequenceEqual(SHA256.HashData(Start)))
                return Refused("The stop request names another start than the one it came with.");

            if (!TryCheckRequest(stop, Ticket, ticket, now, out error))
                return Refused(error);

            #endregion

            #region The session the CPO reported for the start

            if (!TryGetOCPIVersion(record.Version, out var version))
                return Refused($"The start {record.Token} went out on OCPI {record.Version}, which this EMSP no longer offers.", TicketRefusal.Conflict);

            if (!version.TryGetSessionOf(record.AuthRef, out var sessionId, out var isOver))
                return Refused($"'{record.Partner}' has not told this EMSP of the session of {record.Token} yet.", TicketRefusal.Conflict);

            if (isOver)
            {
                await EndTicketStartAsync(record, "ended", now);
                return Refused($"The session of {record.Token} is over already.", TicketRefusal.Conflict);
            }

            #endregion

            if (!TicketStarts.TryTakeNonce(stop.NonceText, stop.At, now, out error, out var notSaved))
                return notSaved
                           ? NotKept(error)
                           : Refused(error);

            #region Countersigned, sent as OCPI STOP_SESSION

            var countersigned  = stop.Countersign(TicketIssuer, record.Token, record.AuthRef, now);
            var commandId      = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

            var answer         = await version.StopSession(
                                           RemoteParty_Id.Parse(record.Partner),
                                           sessionId,
                                           commandId,
                                           new JObject(
                                               new JProperty("charging_ticket",  Convert.ToBase64String(Ticket)),
                                               new JProperty("stop_request",     Convert.ToBase64String(countersigned))
                                           )
                                       );

            if (!answer.Accepted)
            {
                Log.Warning($"A stop of {record.Token} with the charging ticket {ticket.IdText} of '{User.Id}' was not accepted: {answer.Message}", "tickets", "ocpi");
                return TicketCommandResult.Failed($"Nothing was stopped: {answer.Message}", TicketRefusal.Partner);
            }

            await EndTicketStartAsync((TicketStarts.TryGet(record.Token, out var current) ? current : record) with { StopCommand = commandId }, "stopped", now);

            Log.Notice($"'{record.Partner}' accepted the stop of {record.Token} with the charging ticket {ticket.IdText} of '{User.Id}'.", "tickets", "ocpi");

            #endregion

            return TicketCommandResult.Ok(
                       "Countersigned, and sent to the charge point operator, who accepted it.",
                       new JObject(
                           new JProperty("request",  Convert.ToBase64String(countersigned))
                       )
                   );

            TicketCommandResult Refused(String Why, TicketRefusal Refusal = TicketRefusal.Request)
            {
                Log.Info($"'{User.Id}' asked to stop with the charging ticket {TicketId} and was refused: {Why}", "tickets");
                return TicketCommandResult.Failed(Why, Refusal);
            }

            TicketCommandResult NotKept(String Why)
            {
                Log.Error($"'{User.Id}' asked to stop with the charging ticket {TicketId}, and nothing was stopped: {Why}", "tickets", "files");
                return TicketCommandResult.Failed("Nothing was stopped: this EMSP could not write down what it needs to. Ask its operator.", TicketRefusal.NotSaved);
            }

        }

        #endregion


        #region AuthorizeTicketStart(Version, Token, From, Where)

        /// <summary>
        /// What a CPO's real-time authorisation of the token of a start with a
        /// charging ticket comes to, where the library would allow it: refused
        /// anywhere but at the location and EVSE of its start, by anybody but
        /// the CPO it went to, once the session is over, once the ticket ran
        /// out - and null, which changes nothing, for every other token.
        /// </summary>
        /// <param name="Version">The OCPI version asked on.</param>
        /// <param name="Token">The token asked about.</param>
        /// <param name="From">The CPO asking, where the library can tell.</param>
        /// <param name="Where">Where the CPO wants to charge, or null where it did not say.</param>
        public AllowedType? AuthorizeTicketStart(String              Version,
                                                 Token_Id            Token,
                                                 Party_Idv3?         From,
                                                 LocationReference?  Where)
        {

            if (!TicketStarts.TryGet(Token.ToString(), out var start) || start.Version != Version)
                return null;

            if (start.IsOver)
                return AllowedType.BLOCKED;

            if (IssuedTickets.TryGet(start.TicketId, out var issued) && issued.IsRevoked)
                return AllowedType.BLOCKED;

            if (start.TicketNotAfter <= TimeProvider.GetUtcNow())
                return AllowedType.EXPIRED;

            var partner = RemoteParty_Id.Parse(start.Partner);

            if (From.HasValue && (From.Value.CountryCode != partner.CountryCode || From.Value.PartyId != partner.PartyId))
                return AllowedType.NOT_ALLOWED;

            // Said nothing of where: a token of one start is good at one EVSE.
            if (!Where.HasValue || Where.Value.LocationId.ToString() != start.Location)
                return AllowedType.NOT_ALLOWED;

            if (Where.Value.EVSEUIds.Any() && !Where.Value.EVSEUIds.Any(evse => evse.ToString() == start.EVSE))
                return AllowedType.NOT_ALLOWED;

            return null;

        }

        #endregion


        #region (private) TryTicketOf(Owner, TicketId, Ticket, Now, out Decoded, out Error)

        /// <summary>
        /// The ticket a start or a stop request came with: signed by this
        /// EMSP's ticket issuer, for this EMSP, the one the route names,
        /// issued to whoever asks - or to anybody, where Owner is null: a CPO
        /// asks -, and good now.
        /// </summary>
        private Boolean TryTicketOf(String?                                   Owner,
                                    String                                    TicketId,
                                    Byte[]                                    Ticket,
                                    DateTimeOffset                            Now,
                                    [NotNullWhen(true)]  out ChargingTicket?  Decoded,
                                    [NotNullWhen(false)] out String?          Error)
        {

            Decoded = null;

            if (!COSESign.TryParse(Ticket, out var message, out var error) || message.Payload is null)
            {
                Error = $"The ticket is no COSE_Sign with its payload{(error is not null ? $": {error}" : ".")}";
                return false;
            }

            if (!message.Signatures.Any(signature => TicketIssuers.Any(issuer => ChargingTicket.KeyIdOf(signature)?.SequenceEqual(issuer.KeyId) == true &&
                                                                                 ChargingTicket.Verifies(issuer.COSEPublicKey, message, signature, issuer.Algorithm))))
            {
                Error = "The ticket is not signed by this EMSP's ticket issuer.";
                return false;
            }

            if (!ChargingTicket.TryDecode(message.Payload, out var ticket, out Error))
                return false;

            if (!String.Equals(ticket.IdText, TicketId, StringComparison.OrdinalIgnoreCase) ||
                ticket.EMSP != TicketParty ||
                !IssuedTickets.TryGet(ticket.IdText, out var issued) ||
                (Owner is not null && !String.Equals(issued.Owner, Owner, StringComparison.OrdinalIgnoreCase)))
            {
                Error = Owner is not null
                            ? $"This EMSP issued you no ticket '{TicketId}'."
                            : $"It is not the ticket '{TicketId}' of this EMSP.";
                return false;
            }

            if (ticket.NotAfter <= Now)
            {
                Error = $"The ticket '{TicketId}' is good no more.";
                return false;
            }

            if (ticket.NotBefore > Now + TicketRequest.ClockSkew)
            {
                Error = $"The ticket '{TicketId}' is not good yet: from {ticket.NotBefore:yyyy-MM-dd HH:mm} UTC.";
                return false;
            }

            Decoded  = ticket;
            Error    = null;
            return true;

        }

        #endregion

        #region (private static) TryCheckRequest(Request, TicketBytes, Ticket, Now, out Error)

        /// <summary>
        /// A start or a stop request that names the ticket it came with, is
        /// signed by the ticket's key alone, and was made near this EMSP's
        /// clock - which is not asked where Now is null: a station gave its
        /// challenge instead.
        /// </summary>
        private static Boolean TryCheckRequest(TicketRequest                     Request,
                                               Byte[]                            TicketBytes,
                                               ChargingTicket                    Ticket,
                                               DateTimeOffset?                   Now,
                                               [NotNullWhen(false)] out String?  Error)
        {

            if (!Request.Ticket.AsSpan().SequenceEqual(SHA256.HashData(TicketBytes)))
            {
                Error = "The request names another ticket than the one it came with.";
                return false;
            }

            if (!Request.IsSignedBy(Ticket.Key))
            {
                Error = "The request is not signed by the ticket's key, and by nobody else.";
                return false;
            }

            if (Now is DateTimeOffset now && (Request.At - now).Duration() > TicketRequest.ClockSkew)
            {
                Error = $"The request was made {Math.Abs((Request.At - now).TotalMinutes):0} minutes from now, and is taken within {TicketRequest.ClockSkew.TotalMinutes:0}. Is the clock of the device that made it right?";
                return false;
            }

            Error = null;
            return true;

        }

        #endregion


        #region (private) EndTicketStartAsync(Start, State, Now)

        /// <summary>
        /// A start that is over: its token blocked, and the start written down
        /// as refused, stopped, ended or expired.
        /// </summary>
        private async Task EndTicketStartAsync(TicketStart     Start,
                                               String          State,
                                               DateTimeOffset  Now)
        {

            if (TryGetOCPIVersion(Start.Version, out var version) &&
                Token_Id.TryParse(Start.Token, out var tokenId) &&
                version.HasToken(tokenId) &&
                await version.SetTokenValid(tokenId, false) is String notBlocked)
            {
                Log.Error($"The token {Start.Token} of a start that is {State} could not be blocked: {notBlocked}", "tickets", "ocpi");
                return;
            }

            if (!TicketStarts.TrySet(Start with { State = State, EndedAt = Now }, out var error))
                Log.Error($"The token {Start.Token} was blocked, and that its start is {State} could not be written down: {error}", "tickets", "files");

        }

        #endregion

        #region TicketJSONAsync(User, TicketId)

        /// <summary>
        /// A ticket as its holder asks after it - GET /api/v1/tickets/{id} - or
        /// null where it was not issued to that account: from when until when,
        /// and its starts, the newest first, each with what became of it - its
        /// state, the CPO's CommandResults, and the session and the charge
        /// detail record the CPO pushed for its authorization reference, as
        /// OCPI writes them.
        /// </summary>
        public async Task<JObject?> TicketJSONAsync(IUser   User,
                                                    String  TicketId)
        {

            if (!IssuedTickets.TryGet(TicketId.ToUpperInvariant(), out var issued) ||
                !String.Equals(issued.Owner, User.Id.ToString(), StringComparison.OrdinalIgnoreCase))
                return null;

            var now     = TimeProvider.GetUtcNow();
            var starts  = new JArray();

            foreach (var each in TicketStarts.All.Where(start => start.TicketId == issued.Id))
            {

                var start  = await TakeCommandResultsAsync(each, now);

                var json   = new JObject(
                                 new JProperty("start",      start.Start.ToLowerInvariant()),
                                 new JProperty("token",      start.Token),
                                 new JProperty("authRef",    start.AuthRef),
                                 new JProperty("evse",       start.EVSEId ?? start.EVSE),
                                 new JProperty("state",      start.State),
                                 new JProperty("startedAt",  start.StartedAt.ToString("o")),
                                 new JProperty("endedAt",    start.EndedAt?.ToString("o"))
                             );

                if (start.Result     is not null)  json["result"]      = start.Result.    DeepClone();
                if (start.StopResult is not null)  json["stopResult"]  = start.StopResult.DeepClone();

                if (TryGetOCPIVersion(start.Version, out var version))
                {
                    if (version.SessionOf(start.AuthRef) is JObject session)  json["session"]  = AsOCPIWritesIt(session);
                    if (version.CDROf    (start.AuthRef) is JObject cdr)      json["cdr"]      = AsOCPIWritesIt(cdr);
                }

                starts.Add(json);

            }

            return new JObject(
                       new JProperty("id",         issued.Id.ToLowerInvariant()),
                       new JProperty("notBefore",  issued.NotBefore.ToString("o")),
                       new JProperty("notAfter",   issued.NotAfter. ToString("o")),
                       new JProperty("starts",     starts)
                   );

            // Without the version the web interface reads it by.
            static JObject AsOCPIWritesIt(JObject JSON)
            {
                var json = (JObject) JSON.DeepClone();
                json.Remove("version");
                return json;
            }

        }

        #endregion


        #region (private) TakeCommandResultsAsync(Start, Now)

        /// <summary>
        /// The start with the CPO's CommandResults of its START_SESSION and its
        /// STOP_SESSION taken into it, where they came - written down, so that
        /// they outlast a restart: the library holds them in memory alone. A
        /// start whose CommandResult is anything but ACCEPTED failed, and its
        /// token is blocked.
        /// </summary>
        private async Task<TicketStart> TakeCommandResultsAsync(TicketStart     Start,
                                                                DateTimeOffset  Now)
        {

            if (!TryGetOCPIVersion(Start.Version, out var version))
                return Start;

            var taken = Start;

            if (taken.Result is null && taken.StartCommand is String startCommand && version.TryGetCommandResult(startCommand, out var result))
                taken = taken with { Result = Received(result) };

            if (taken.StopResult is null && taken.StopCommand is String stopCommand && version.TryGetCommandResult(stopCommand, out var stopResult))
                taken = taken with { StopResult = Received(stopResult) };

            if (ReferenceEquals(taken, Start))
                return Start;

            if (!taken.IsOver && taken.Result?.Value<String>("result") is String answered && answered != "ACCEPTED")
            {
                Log.Warning($"'{taken.Partner}' answered the start {taken.Token} with {answered}, and its token was blocked.", "tickets", "ocpi");
                await EndTicketStartAsync(taken, "failed", Now);
                return taken with { State = "failed", EndedAt = Now };
            }

            if (!TicketStarts.TrySet(taken, out var error))
                Log.Error($"The CommandResult of the start {taken.Token} could not be written down: {error}", "tickets", "files");

            return taken;

            JObject Received(JObject Answer)
            {
                var json = (JObject) Answer.DeepClone();
                json["receivedAt"] = Now.ToString("o");
                return json;
            }

        }

        #endregion

        #region (private) SweepTicketStartsAsync()

        /// <summary>
        /// The CPO's CommandResults taken into the starts, and the tokens of
        /// the starts that are over blocked: whose CommandResult was not
        /// ACCEPTED, whose ticket ran out, or whose session the CPO reported
        /// COMPLETED.
        /// </summary>
        private async Task SweepTicketStartsAsync()
        {

            try
            {

                var now = TimeProvider.GetUtcNow();

                // The CPO's CommandResults taken while the library holds them,
                // for a day after a ticket ran out at the most.
                foreach (var each in TicketStarts.All.Where(start => start.TicketNotAfter > now - TimeSpan.FromDays(1)))
                {

                    var start = await TakeCommandResultsAsync(each, now);

                    if (start.IsOver)
                        continue;

                    if (start.TicketNotAfter <= now)
                    {
                        await EndTicketStartAsync(start, "expired", now);
                        Log.Info($"The ticket of the start {start.Token} ran out, and its token was blocked.", "tickets");
                    }

                    else if (TryGetOCPIVersion(start.Version, out var version) &&
                             version.TryGetSessionOf(start.AuthRef, out _, out var isOver) &&
                             isOver)
                    {
                        await EndTicketStartAsync(start, "ended", now);
                        Log.Info($"'{start.Partner}' reported the session of {start.Token} over, and its token was blocked.", "tickets");
                    }

                }

            }
            catch (Exception e)
            {
                Log.Exception(e, "The starts with charging tickets could not be looked at", "tickets");
            }

        }

        #endregion

    }

}
