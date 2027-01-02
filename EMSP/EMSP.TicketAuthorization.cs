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

using System.Security.Cryptography;

using Newtonsoft.Json.Linq;

using cloud.charging.open.protocols.OCPI;
using cloud.charging.open.protocols.WWCP.ChargingTickets;
using cloud.charging.open.EMSP.OCPI;
using cloud.charging.open.EMSP.Tickets;

#endregion

namespace cloud.charging.open.EMSP
{

    #region TicketAuthorization

    /// <summary>
    /// What this EMSP answers a CPO that asks whether a charge may start on a
    /// charging ticket shown at its station.
    /// </summary>
    /// <param name="Allowed">ALLOWED, or why not in the words of OCPI.</param>
    /// <param name="TicketId">The ticket's id: the contract id of the answer.</param>
    /// <param name="Why">Why not, in a sentence for the CPO: it says nothing of the account.</param>
    /// <param name="AuthRef">The authorization reference, where it is allowed.</param>
    public sealed record TicketAuthorization(AllowedType  Allowed,
                                             String       TicketId,
                                             String?      Why       = null,
                                             String?      AuthRef   = null)
    {

        /// <summary>Whether the charge may start.</summary>
        public Boolean  IsAllowed
            => Allowed == AllowedType.ALLOWED;

    }

    #endregion


    /// <summary>
    /// A charging ticket shown at a station by a phone that is offline, while
    /// the station reaches its CSMS (whitepaper ChargingTickets, section 10.12):
    /// the CPO asks this EMSP in real time, with OCPI's
    /// POST tokens/{uid}/authorize - or the message AuthorizeToken over a line
    /// - and the ticket's id as the uid.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The id alone says nothing: every CPO the ticket was shown to knows it.
    /// So the CPO sends what it was shown beside the location reference, as
    /// START_SESSION has it: "charging_ticket" and "start_request", the
    /// COSE_Sign of each in Base64. The start request is of version 2 - the
    /// station gave the challenge in it, and checked it: this EMSP can not.
    /// Its "at" is told and not checked, as at a station offline.
    /// </para>
    /// <para>
    /// One ticket, one charge: a ticket allowed here is started on, and nowhere
    /// else. That is written down before it is said, and takes the place of the
    /// nonce. The CPO may ask again - the answer got lost, the plug did not
    /// hold - and gets the same authorization reference: for the same start
    /// request while the charge is not over, for a new one of the holder at the
    /// same EVSE while the CPO reported no session for it.
    /// </para>
    /// </remarks>
    public partial class EMSP
    {

        #region Data

        /// <summary>What a CPO sends beside the location reference: the ticket, and the start request.</summary>
        public const String  ChargingTicketField     = "charging_ticket";
        public const String  StartRequestField       = "start_request";

        /// <summary>The state of a start a CPO was allowed at its station, until its session is over.</summary>
        public const String  AuthorizedAtStation     = "authorized";

        /// <summary>The longest ticket or start request taken, in Base64: 16 KiB of it, as everywhere here.</summary>
        private const Int32  MaxTicketEvidence       = 16 * 1024 * 4 / 3 + 4;

        /// <summary>Held while a ticket is looked up as unused and written down as used.</summary>
        private readonly Lock  ticketUseLock         = new ();

        #endregion


        #region (private) IsStartedAtAStation(TicketId)

        /// <summary>
        /// Whether a CPO was allowed to start on the ticket at its station: it
        /// is good for that charge alone.
        /// </summary>
        private Boolean IsStartedAtAStation(String TicketId)

            => TicketStarts.TryGet(TicketId, out _);

        #endregion

        #region AuthorizeTicketAtStation(Version, TokenId, Type, From, Where, Beside)

        /// <summary>
        /// Whether a charge may start on a charging ticket shown at a station of
        /// the CPO asking - or null, where the token names no ticket of this
        /// EMSP.
        /// </summary>
        /// <param name="Version">The OCPI version asked on.</param>
        /// <param name="TokenId">The token asked about: the ticket's id, in either case.</param>
        /// <param name="Type">Its type: APP_USER, as the CDR will have it.</param>
        /// <param name="From">The CPO asking, as its access token or its line proves it, or null where that tells none.</param>
        /// <param name="Where">Where it wants to charge.</param>
        /// <param name="Beside">What it sent beside that: the ticket and the start request.</param>
        public TicketAuthorization? AuthorizeTicketAtStation(OCPIVersion         Version,
                                                             Token_Id            TokenId,
                                                             TokenType           Type,
                                                             Party_Idv3?         From,
                                                             LocationReference?  Where,
                                                             JObject?            Beside)
        {

            var id = TicketIdOf(TokenId.ToString());

            // All 32 characters: the first 20 may be the UID of a card.
            if (Type != TokenType.APP_USER || id.Length != 32 || TicketOfIdentifier(id) is not IssuedTicket issued)
                return null;

            var now = TimeProvider.GetUtcNow();

            #region The ticket, as this EMSP remembers it

            if (!From.HasValue)
                return Refused(AllowedType.NOT_ALLOWED, "This EMSP can not tell which CPO asks.");

            if (issued.IsRevoked)
                return Refused(AllowedType.BLOCKED,     "The ticket was taken back.");

            if (issued.NotAfter <= now)
                return Refused(AllowedType.EXPIRED,     "The ticket is good no more.");

            #endregion

            #region The ticket and the start request, as the station was shown them

            if (!TryEvidence(ChargingTicketField, out var ticketBytes) ||
                !TryEvidence(StartRequestField,   out var startBytes))
                return Refused(AllowedType.NOT_ALLOWED, $"A charging ticket is decided on by what was shown at the station: send \"{ChargingTicketField}\" and \"{StartRequestField}\" beside the location, each in Base64.");

            if (!TryTicketOf(null, issued.Id, ticketBytes, now, out var ticket, out var error))
                return Refused(AllowedType.NOT_ALLOWED, error);

            if (!TicketRequest.TryParse(startBytes, TicketRequest.StartType, TicketRequest.OfflineVersion, out var start, out error))
                return Refused(AllowedType.NOT_ALLOWED, error);

            if (!TryCheckRequest(start, ticketBytes, ticket, null, out error))
                return Refused(AllowedType.NOT_ALLOWED, error);

            // Why not is the driver's to know, not the CPO's.
            if (WhyNotActive(issued.Owner) is String notActive)
                return Refused(AllowedType.BLOCKED,     "This EMSP allows no charge on this ticket.", notActive);

            #endregion

            #region The EVSE of the start request: this CPO's, and the one it asks about

            if (!Version.TryFindEVSE(start.EVSE!, out var at, From.Value))
                return Refused(AllowedType.NOT_ALLOWED, $"The start request names the EVSE '{start.EVSE}', and this EMSP knows no such EVSE of '{From.Value}'.");

            if (!Where.HasValue ||
                Where.Value.LocationId.ToString() != at.Location ||
                (Where.Value.EVSEUIds.Any() && !Where.Value.EVSEUIds.Any(evse => evse.ToString() == at.EVSEUId)))
                return Refused(AllowedType.NOT_ALLOWED, $"The start request names the EVSE '{start.EVSE}', and the CPO asks about another place.");

            if (ticket.Conditions is { IsEmpty: false } conditions &&
                conditions.WhyNotHeldAt(at.Country, at.CPO, at.EVSEId, at.PowerTypes ?? []) is String notHeld)
                return Refused(AllowedType.NOT_ALLOWED, notHeld);

            #endregion

            #region One ticket, one charge - written down before it is said

            var digest = TicketRequest.Digest(startBytes);

            lock (ticketUseLock)
            {

                if (TicketStarts.TryGet(issued.Id, out var before))
                {

                    // The sweep blocks a start whose session is over a little later.
                    var isOver       =  before.IsOver ||
                                        Version.CDROf(before.AuthRef) is not null ||
                                       (Version.TryGetSessionOf(before.AuthRef, out _, out var sessionIsOver) && sessionIsOver);

                    var isAskedAgain = !isOver                                     &&
                                        before.Version == Version.Label            &&
                                        before.Partner == at.Partner.ToString()    &&
                                        before.EVSE    == at.EVSEUId               &&
                                       (before.Start   == digest || !IsReportedUsed(issued));

                    if (!isAskedAgain)
                        return Refused(AllowedType.NOT_ALLOWED, "The ticket was started on already: one ticket, one charge.");

                    if (before.Start != digest && !TicketStarts.TrySet(before with { Start = digest }, out error))
                        return NotKept(error);

                    return Allowed(before.AuthRef, " again");

                }

                if (TicketStarts.All.Any(other => other.TicketId == issued.Id && other.State is not ("refused" or "failed")) ||
                    IsReportedUsed(issued))
                    return Refused(AllowedType.NOT_ALLOWED, "The ticket was started on already: one ticket, one charge.");

                var authRef = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

                if (!TicketStarts.TrySet(new TicketStart(
                                             issued.Id,
                                             authRef,
                                             issued.Owner,
                                             issued.Id,
                                             ticket.NotAfter,
                                             digest,
                                             Version.Label,
                                             at.Partner.ToString(),
                                             at.Location,
                                             at.EVSEUId,
                                             now,
                                             AuthorizedAtStation,
                                             null,
                                             EVSEId: start.EVSE
                                         ), out error))
                    return NotKept(error);

                return Allowed(authRef);

            }

            #endregion


            Boolean TryEvidence(String Name, out Byte[] Bytes)
            {

                Bytes = [];

                if (Beside?[Name] is not JValue { Type: JTokenType.String } value ||
                    value.Value<String>() is not { Length: > 0 and <= MaxTicketEvidence } text)
                    return false;

                var bytes = new Byte[text.Length];

                if (!Convert.TryFromBase64String(text, bytes, out var length) || length == 0)
                    return false;

                Bytes = bytes[..length];
                return true;

            }

            TicketAuthorization Allowed(String AuthRef, String Again = "")
            {
                Log.Notice($"'{From}' may start on the charging ticket {issued.Id} of '{issued.Owner}' at '{at.EVSEId}'{Again}: it was shown at the station.", "tickets", "ocpi");
                return new TicketAuthorization(AllowedType.ALLOWED, issued.Id, AuthRef: AuthRef);
            }

            TicketAuthorization Refused(AllowedType Answer, String Why, String? ForTheLog = null)
            {
                Log.Info($"'{From?.ToString() ?? "a CPO"}' asked to start on the charging ticket {issued.Id} and was answered {Answer}: {ForTheLog ?? Why}", "tickets", "ocpi");
                return new TicketAuthorization(Answer, issued.Id, Why);
            }

            TicketAuthorization NotKept(String Why)
            {
                Log.Error($"'{From}' asked to start on the charging ticket {issued.Id}, and was not allowed to: {Why}", "tickets", "files");
                return new TicketAuthorization(AllowedType.NOT_ALLOWED, issued.Id, "This EMSP could not write down what it needs to.");
            }

        }

        #endregion

        #region (private) IsReportedUsed(Ticket)

        /// <summary>
        /// Whether a CPO reported a session or a charge detail record that names
        /// the ticket: started on at a station, this one or one offline.
        /// </summary>
        private Boolean IsReportedUsed(IssuedTicket Ticket)

            => OCPIVersions.SelectMany(version => version.Sessions.Concat(version.CDRs)).
                            Any       (reported => TicketsOfCDR(reported).Any(ticket => ticket.Id == Ticket.Id));

        #endregion

    }

}
