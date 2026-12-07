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

using System.Text.RegularExpressions;

using Newtonsoft.Json.Linq;

using org.GraphDefined.Vanaheimr.Hermod.HTTP;

using cloud.charging.open.protocols.OCPI;
using cloud.charging.open.EMSP.OCPI;
using cloud.charging.open.EMSP.Tickets;

#endregion

namespace cloud.charging.open.EMSP
{

    /// <summary>
    /// A charging ticket started on twice - at two stations offline, both
    /// before they learned of the other (whitepaper ChargingTickets, section
    /// 10.9). The app never does that: the ticket key was copied. This EMSP
    /// pays both charges, as the ticket promised, and takes back every open
    /// ticket of the account, the one used twice among them, so that the
    /// next status list names them. It learns of it from two charge detail
    /// records naming the ticket's id - the token of a start offline, as
    /// against the token of this start alone that a start through this EMSP
    /// has -, or from a CSMS that saw the ticket in the transactions of two
    /// of its stations and says so first.
    /// </summary>
    public partial class EMSP
    {

        #region Data

        /// <summary>Who took the tickets back, as their records say it.</summary>
        public const String  DoubleUseRevoker  = "doubleUse";

        /// <summary>The full id of a ticket, and the first 20 characters of it OCPP 1.6 has room for.</summary>
        private static readonly Regex  TicketIdPattern  = new ("^[0-9A-F]{32}$|^[0-9A-F]{20}$", RegexOptions.Compiled);

        #endregion

        #region Properties

        /// <summary>The double uses of tickets this EMSP learned of.</summary>
        public TicketDoubleUseLog  TicketDoubleUses  { get; private set; } = default!;

        #endregion


        #region (private) TicketIdOf(Identifier)

        /// <summary>
        /// A token as a ticket's id is compared: normalized, and without this
        /// EMSP's party where a station of OCPP 1.6 put it before the id -
        /// "DE*GDF*" and all 32 characters of the id, the idTag of a ticket
        /// under 1.6 (whitepaper ChargingTickets, section 10.8). The idTag of
        /// a ticket of another EMSP stays as it is, and names no ticket here.
        /// </summary>
        private String TicketIdOf(String Identifier)
        {

            var id     = Normalized(Identifier);
            var party  = Normalized(TicketParty);

            return id.Length == party.Length + 32 && id.StartsWith(party, StringComparison.Ordinal)
                       ? id[party.Length..]
                       : id;

        }

        #endregion

        #region TicketOfIdentifier(Identifier)

        /// <summary>
        /// The ticket a token of a start offline names: its full id, in either
        /// case, with this EMSP's party before it or without - or the first 20
        /// characters of it, as a station of OCPP 1.6 may still carry it, where
        /// they are the start of the id of exactly one ticket.
        /// </summary>
        public IssuedTicket? TicketOfIdentifier(String Identifier)
        {

            var id = TicketIdOf(Identifier);

            if (!TicketIdPattern.IsMatch(id))
                return null;

            if (id.Length == 32)
                return IssuedTickets.TryGet(id, out var ticket) ? ticket : null;

            var matches = IssuedTickets.All.Where(ticket => ticket.Id.StartsWith(id, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();

            return matches.Length == 1 ? matches[0] : null;

        }

        #endregion

        #region (private) TicketsOfCDR(CDR)

        /// <summary>The tickets a charge detail record names as its token.</summary>
        private IEnumerable<IssuedTicket> TicketsOfCDR(JObject CDR)

            => Identifiers(CDR).Select(TicketOfIdentifier).
                                OfType<IssuedTicket>().
                                DistinctBy(ticket => ticket.Id);

        #endregion

        #region (private static) CDRKey(CDR) / CDRUse(CDR)

        /// <summary>A charge detail record told apart from every other: whose, and its id.</summary>
        private static String CDRKey(JObject CDR)

            => $"{CDR.Value<String>("country_code")}*{CDR.Value<String>("party_id")}*{CDR.Value<String>("id")}";

        /// <summary>A use as a charge detail record tells it.</summary>
        private static JObject CDRUse(JObject CDR)
        {

            var location  = CDR["cdr_location"] as JObject ?? CDR["location"] as JObject;

            var use       = new JObject(
                                new JProperty("cdr",          CDR.Value<String>("id")),
                                new JProperty("countryCode",  CDR.Value<String>("country_code")),
                                new JProperty("partyId",      CDR.Value<String>("party_id")),
                                new JProperty("start",        CDR.Value<String>("start_date_time")),
                                new JProperty("end",          CDR.Value<String>("end_date_time") ?? CDR.Value<String>("stop_date_time"))
                            );

            if (location?.Value<String>("id")       is String locationId)
                use.Add("locationId", locationId);

            if (location?.Value<String>("evse_uid") is String evseUId)
                use.Add("evseUId",    evseUId);

            return use;

        }

        #endregion

        #region (internal) TicketCDRAddedAsync(CDR)

        /// <summary>
        /// A charge detail record a roaming partner sent: where it names a
        /// ticket that another one names as well, the ticket was started on
        /// twice. Nothing of it reaches the partner: what goes wrong here is
        /// logged, and the CDR is kept as it was sent.
        /// </summary>
        internal async Task TicketCDRAddedAsync(JObject CDR)
        {

            try
            {

                foreach (var ticket in TicketsOfCDR(CDR).ToArray())
                {

                    var uses = OCPIVersions.SelectMany(version => version.CDRs).
                                            Where     (cdr => TicketsOfCDR(cdr).Any(other => other.Id == ticket.Id)).
                                            DistinctBy(CDRKey).
                                            ToArray();

                    if (!uses.Any(cdr => CDRKey(cdr) == CDRKey(CDR)))
                        uses = [.. uses, CDR];

                    if (uses.Length < 2)
                        continue;

                    await DoubleUseAsync(ticket,
                                         TicketDoubleUse.FromCDRs,
                                         $"{CDR.Value<String>("country_code")}*{CDR.Value<String>("party_id")}",
                                         new JArray(uses.Select(CDRUse)));

                }

            }
            catch (Exception e)
            {
                Log.Exception(e, $"A charge detail record ({CDR.Value<String>("id")}) could not be checked for a ticket started on twice", "tickets", "ocpi");
            }

        }

        #endregion

        #region ReportTicketDoubleUseAsync(Report, Partner)

        /// <summary>
        /// A CSMS's report of a ticket it saw in the transactions of two of its
        /// stations, sent on by its charge point operator with the token this
        /// EMSP gave it:
        /// <code>{"ticketId": "...", "emsp": "DE*GDF", "uses": [ { ... }, { ... } ]}</code>
        /// </summary>
        /// <param name="Report">The report, as JSON.</param>
        /// <param name="Partner">The roaming partner that sent it.</param>
        public async Task<(HTTPStatusCode Status, JObject Answer)> ReportTicketDoubleUseAsync(JObject  Report,
                                                                                            String   Partner)
        {

            if (Report.Value<String>("ticketId") is not { Length: > 0 } ticketId ||
                !TicketIdPattern.IsMatch(TicketIdOf(ticketId)))
                return (HTTPStatusCode.BadRequest, Error($"A report of a double use names its ticket: \"ticketId\", its id in hex - all 32 characters, or the first 20, or the idTag \"{TicketParty}*\" and the id."));

            if (Report.Value<String>("emsp") is not { Length: > 0 } emsp ||
                Normalized(emsp) != Normalized(TicketParty))
                return (HTTPStatusCode.BadRequest, Error($"A report of a double use names the EMSP of the ticket: \"emsp\" says \"{TicketParty}\" here."));

            if (Report["uses"] is not JArray uses || uses.OfType<JObject>().Count() < 2 || uses.Count != uses.OfType<JObject>().Count())
                return (HTTPStatusCode.BadRequest, Error("A report of a double use names its uses: \"uses\", two of them at least, each an object."));

            if (TicketOfIdentifier(ticketId) is not IssuedTicket ticket)
                return (HTTPStatusCode.NotFound, Error($"This EMSP issued no ticket '{ticketId}'."));

            var doubleUse = await DoubleUseAsync(ticket, TicketDoubleUse.FromCSMS, Partner, uses);

            return (HTTPStatusCode.OK, new JObject(
                       new JProperty("ticketId",  ticket.Id),
                       new JProperty("revoked",   doubleUse.Revoked.Count)
                   ));

            static JObject Error(String Message)
                => new (new JProperty("description", Message));

        }

        #endregion

        #region (private) DoubleUseAsync(Ticket, Source, Partner, Uses)

        /// <summary>
        /// A ticket started on twice: every open ticket of its account taken
        /// back, the one used twice among them, and written down why.
        /// </summary>
        private async Task<TicketDoubleUse> DoubleUseAsync(IssuedTicket  Ticket,
                                                           String        Source,
                                                           String?       Partner,
                                                           JArray        Uses)
        {

            var now      = TimeProvider.GetUtcNow();
            var revoked  = new List<String>();

            foreach (var open in IssuedTickets.OfOwner(Ticket.Owner).Where(open => open.IsOpen(now)))
                if ((await RevokeTicketAsync(open.Id, DoubleUseRevoker)).Success)
                    revoked.Add(open.Id);

            var doubleUse = new TicketDoubleUse(Ticket.Id, Ticket.Owner, Source, Partner, now, revoked, Uses);

            if (!TicketDoubleUses.TryAdd(doubleUse, out var error))
                Log.Error($"The double use of the ticket {Ticket.Id} could not be written down: {error}", "tickets");

            Log.Warning($"The ticket {Ticket.Id} of '{Ticket.Owner}' was started on twice ({Uses.Count} uses, {(Source == TicketDoubleUse.FromCSMS ? "reported by" : "in the CDRs of")} {Partner ?? "a roaming partner"}): its key was copied. {revoked.Count} open ticket(s) of the account taken back.", "tickets", "security");

            return doubleUse;

        }

        #endregion

        #region PartnerOfOCPIToken(Authorization)

        /// <summary>
        /// The charge point operator that the given authorization names by the
        /// token this EMSP gave it - as it is, or in Base64 as OCPI 2.2 has it -
        /// where that token is allowed; null otherwise.
        /// </summary>
        public RemotePartySummary? PartnerOfOCPIToken(IHTTPAuthentication? Authorization)
        {

            if (Authorization is not HTTPTokenAuthentication token)
                return null;

            var candidates = new List<AccessToken>();

            if (AccessToken.TryParse          (token.Token, out var raw))
                candidates.Add(raw);

            if (AccessToken.TryParseFromBASE64(token.Token, out var decoded))
                candidates.Add(decoded);

            return OCPIVersions.SelectMany(version => version.RemoteParties).
                                FirstOrDefault(party => party.Role           == Role.CPO           &&
                                                        party.OurTokenStatus == AccessStatus.ALLOWED &&
                                                        party.OurToken.HasValue                    &&
                                                        candidates.Contains(party.OurToken.Value));

        }

        #endregion

        #region TicketDoubleUsesJSON()

        /// <summary>
        /// The double uses of tickets this EMSP learned of, the newest first.
        /// </summary>
        public JObject TicketDoubleUsesJSON()

            => new (
                   new JProperty("doubleUses", new JArray(TicketDoubleUses.All.Select(doubleUse => doubleUse.ToJSON())))
               );

        #endregion

    }

}
