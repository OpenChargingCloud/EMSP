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

using Newtonsoft.Json.Linq;

using cloud.charging.open.protocols.WWCP.Node.Configuration;

#endregion

namespace cloud.charging.open.EMSP.Configuration
{

    /// <summary>
    /// The "contracts" section of the configuration file: whether anybody may
    /// sign up for an account, and how long a contract certificate is good
    /// for.
    /// </summary>
    /// <remarks>
    /// Read once, at the start, like the OCPI identity: the sign-up is a
    /// route that is either registered or not, and the validity is written
    /// into certificates that outlive any change to it.
    ///
    /// Who this EMSP is in its certificates - the country, the provider, the
    /// name in every subject - is not here: it is the OCPI identity, because
    /// an eMAID starts with the same country code and provider identification
    /// a roaming partner knows this EMSP by, and one EMSP has one of each.
    /// </remarks>
    /// <param name="SelfSignUp">Whether anybody may sign up for an account and become a driver.</param>
    /// <param name="ValidityDays">How many days a contract certificate is good for.</param>
    /// <param name="ApproveDrivers">Whether an account that signed up waits for the operator to let it in.</param>
    /// <param name="TicketLimits">The most a charging ticket may promise, where a driver has no limits of their own.</param>
    /// <param name="TicketConditions">Where every charging ticket has to say it may be used, where a driver has no conditions of their own.</param>
    /// <param name="AcceptTicketsV1">Whether a request for a ticket of version 1, without conditions, is still signed - for the time the apps take to write version 2.</param>
    /// <param name="SignatureAlgorithms">The algorithms an account key and a ticket key may be of, the first what this EMSP makes its own keys of: ML-DSA-44-Ed25519 alone, unless the file says otherwise.</param>
    /// <param name="TicketStatusHours">How many hours a signed status list of the tickets - the tickets taken back, for a station that decides by itself - may be believed.</param>
    /// <param name="OfflineTickets">The one kind of ticket every app asks for to charge at a station offline: its limits, how many days it is good for and how many an app holds - the same for all, so that the limits single nobody out. Where the file says nothing, the ticket limits of this EMSP.</param>
    public sealed record ContractsConfiguration(Boolean?               SelfSignUp      = null,
                                                UInt32?                ValidityDays    = null,
                                                Boolean?                   ApproveDrivers    = null,
                                                Drivers.TicketLimits?      TicketLimits      = null,
                                                Tickets.TicketConditions?  TicketConditions  = null,
                                                Boolean?                   AcceptTicketsV1   = null,
                                                IReadOnlyList<org.GraphDefined.Vanaheimr.Illias.COSEAlgorithm>?  SignatureAlgorithms  = null,
                                                UInt32?                    TicketStatusHours = null,
                                                Drivers.TicketLimits?      OfflineTickets    = null)
    {

        #region Data

        /// <summary>
        /// The name of the section in the configuration file.
        /// </summary>
        public const String   SectionName           = "contracts";

        /// <summary>
        /// Anybody may sign up, unless the file says otherwise: an EMSP with
        /// no drivers has nothing to do.
        /// </summary>
        public const Boolean  DefaultSelfSignUp     = true;

        /// <summary>
        /// Two years: what the ISO 15118-2 profile gives a contract
        /// certificate.
        /// </summary>
        public const UInt32   DefaultValidityDays   = 730;

        /// <summary>
        /// One day is the least a certificate is worth issuing for.
        /// </summary>
        public const UInt32   MinValidityDays       = 1;

        /// <summary>
        /// Ten years is more than any contract runs, and more than a vehicle
        /// should carry the same key.
        /// </summary>
        public const UInt32   MaxValidityDays       = 3650;

        /// <summary>
        /// An account is let in the moment it signs up, unless the file says
        /// otherwise: the operator decides on its cards anyway.
        /// </summary>
        public const Boolean  DefaultApproveDrivers = false;

        /// <summary>
        /// Whether a request for a ticket of version 1 is signed, where the
        /// file says nothing: yes, for now - the apps that write version 1
        /// keep working until they write version 2, and a later release turns
        /// it off.
        /// </summary>
        public const Boolean  DefaultAcceptTicketsV1 = true;

        /// <summary>
        /// The algorithms a key may be of, where the file says nothing:
        /// ML-DSA-44 and Ed25519 as one composite, alone - ES256 is accepted
        /// where the file lists it, for the keys made before.
        /// </summary>
        public static IReadOnlyList<org.GraphDefined.Vanaheimr.Illias.COSEAlgorithm>  DefaultSignatureAlgorithms
            => Tickets.TicketAlgorithms.Default;

        /// <summary>
        /// How long a signed status list of the tickets is believed, where
        /// the file says nothing: a day. A station offline starts on a ticket
        /// of this EMSP by itself for that long after the list it holds was
        /// signed, and not longer - the longer, the longer a ticket taken
        /// back may still charge there.
        /// </summary>
        public const UInt32   DefaultTicketStatusHours = 24;

        /// <summary>An hour is the least: a station has to get the list in that time.</summary>
        public const UInt32   MinTicketStatusHours     = 1;

        /// <summary>A week is the most: a ticket taken back charges no longer than that.</summary>
        public const UInt32   MaxTicketStatusHours     = 168;

        #endregion


        #region (static) TryParse(JSON, out Configuration, out Error)

        /// <summary>
        /// The section as the file wrote it, or the sentence that says what
        /// is wrong with it.
        /// </summary>
        public static Boolean TryParse(JObject                                          JSON,
                                       [NotNullWhen(true)]  out ContractsConfiguration?  Configuration,
                                       [NotNullWhen(false)] out String?                  Error)
        {

            Configuration  = null;
            Error          = null;

            if (!ConfigurationReader.TryReadBoolean(JSON, "selfSignUp",     SectionName,                                   out var selfSignUp,     out Error) ||
                !ConfigurationReader.TryReadUInt32 (JSON, "validityDays",   SectionName, MinValidityDays, MaxValidityDays, out var validityDays,   out Error) ||
                !ConfigurationReader.TryReadBoolean(JSON, "approveDrivers", SectionName,                                   out var approveDrivers, out Error) ||
                !ConfigurationReader.TryReadBoolean(JSON, "acceptTicketsV1", SectionName,                                  out var ticketsV1,      out Error) ||
                !ConfigurationReader.TryReadUInt32 (JSON, "ticketStatusHours", SectionName, MinTicketStatusHours, MaxTicketStatusHours, out var statusHours, out Error) ||
                !ConfigurationReader.TryReadStrings(JSON, "signatureAlgorithms", SectionName, 8, 64,                       out var algorithmNames, out Error))
            {
                return false;
            }

            List<org.GraphDefined.Vanaheimr.Illias.COSEAlgorithm>? signatureAlgorithms = null;

            if (algorithmNames is not null)
            {

                signatureAlgorithms = [];

                foreach (var algorithmName in algorithmNames)
                {

                    if (!Tickets.TicketAlgorithms.TryParse(algorithmName, out var algorithm))
                    {
                        Error = $"'{SectionName}.signatureAlgorithms' knows {Tickets.TicketAlgorithms.Names(Tickets.TicketAlgorithms.Known)}, and not '{algorithmName}'.";
                        return false;
                    }

                    if (!signatureAlgorithms.Contains(algorithm))
                        signatureAlgorithms.Add(algorithm);

                }

                if (signatureAlgorithms.Count == 0)
                {
                    Error = $"'{SectionName}.signatureAlgorithms' names one algorithm at least: no key could be accepted otherwise.";
                    return false;
                }

            }

            Drivers.TicketLimits? ticketLimits = null;

            if (JSON["ticketLimits"] is JToken limitsToken && limitsToken.Type != JTokenType.Null)
            {

                if (limitsToken is not JObject limitsJSON)
                {
                    Error = $"'{SectionName}.ticketLimits' must be a JSON object.";
                    return false;
                }

                if (!Drivers.TicketLimits.TryParse(limitsJSON, $"{SectionName}.ticketLimits", (UInt32) EMSP.MaxTicketValidity.TotalDays, out ticketLimits, out Error))
                    return false;

            }

            Drivers.TicketLimits? offlineTickets = null;

            if (JSON["offlineTickets"] is JToken offlineToken && offlineToken.Type != JTokenType.Null)
            {

                if (offlineToken is not JObject offlineJSON)
                {
                    Error = $"'{SectionName}.offlineTickets' must be a JSON object.";
                    return false;
                }

                if (!Drivers.TicketLimits.TryParse(offlineJSON, $"{SectionName}.offlineTickets", (UInt32) EMSP.MaxTicketValidity.TotalDays, out offlineTickets, out Error))
                    return false;

                if (offlineTickets.MaxKWh is null && offlineTickets.MaxMinutes is null)
                {
                    Error = $"'{SectionName}.offlineTickets' names \"maxKWh\" or \"maxMinutes\": a station offline starts on no ticket without a limit.";
                    return false;
                }

            }

            Tickets.TicketConditions? ticketConditions = null;

            if (JSON["ticketConditions"] is JToken conditionsToken && conditionsToken.Type != JTokenType.Null)
            {

                if (conditionsToken is not JObject conditionsJSON)
                {
                    Error = $"'{SectionName}.ticketConditions' must be a JSON object.";
                    return false;
                }

                if (!Tickets.TicketConditions.TryParse(conditionsJSON, $"{SectionName}.ticketConditions", out ticketConditions, out Error))
                    return false;

            }

            Configuration = new ContractsConfiguration(selfSignUp, validityDays, approveDrivers, ticketLimits, ticketConditions, ticketsV1, signatureAlgorithms, statusHours, offlineTickets);
            return true;

        }

        #endregion

        #region ToJSON()

        /// <summary>
        /// The section as it is written to the file: only what was said.
        /// </summary>
        public JObject ToJSON()
        {

            var json = new JObject();

            if (SelfSignUp.  HasValue)  json.Add("selfSignUp",   SelfSignUp.  Value);
            if (ValidityDays.HasValue)  json.Add("validityDays", ValidityDays.Value);
            if (ApproveDrivers.HasValue) json.Add("approveDrivers", ApproveDrivers.Value);
            if (TicketLimits is not null) json.Add("ticketLimits", TicketLimits.ToJSON());
            if (TicketConditions is not null) json.Add("ticketConditions", TicketConditions.ToJSON());
            if (AcceptTicketsV1.HasValue) json.Add("acceptTicketsV1", AcceptTicketsV1.Value);
            if (SignatureAlgorithms is not null) json.Add("signatureAlgorithms", new JArray(SignatureAlgorithms.Select(algorithm => algorithm.Name)));
            if (TicketStatusHours.HasValue) json.Add("ticketStatusHours", TicketStatusHours.Value);
            if (OfflineTickets is not null) json.Add("offlineTickets", OfflineTickets.ToJSON());

            return json;

        }

        #endregion

        #region (override) ToString()

        public override String ToString()

            => $"contracts ({(SelfSignUp ?? DefaultSelfSignUp ? "sign-up open" : "sign-up closed")}{(ApproveDrivers ?? DefaultApproveDrivers ? ", drivers let in by the operator" : "")}, {ValidityDays ?? DefaultValidityDays} days)";

        #endregion

    }

}
