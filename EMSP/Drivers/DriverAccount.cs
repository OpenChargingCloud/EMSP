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
using System.Globalization;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

#endregion

namespace cloud.charging.open.EMSP.Drivers
{

    /// <summary>
    /// Where a driver's account stands with this EMSP.
    /// </summary>
    public enum DriverAccountState
    {

        /// <summary>
        /// Signed up, and the operator has not let it in yet - where this EMSP
        /// asks for that. It may sign in and look, and bring nothing, ask for
        /// nothing and start nothing.
        /// </summary>
        Pending,

        /// <summary>
        /// Let in: it may bring cards, keys and ask for tickets and contracts.
        /// </summary>
        Active,

        /// <summary>
        /// Stopped by the operator: its cards blocked, its tickets taken back,
        /// and nothing new until it is let in again.
        /// </summary>
        Suspended

    }


    /// <summary>
    /// The most a charging ticket may promise: each limit optional, and a
    /// ticket that a limit applies to has to name one no higher.
    /// </summary>
    /// <param name="MaxKW">The most power a charge may draw.</param>
    /// <param name="MaxKWh">The most energy a charge may take.</param>
    /// <param name="MaxMinutes">The longest a charge may take.</param>
    /// <param name="MaxValidityDays">The longest a ticket may be good for, in days.</param>
    /// <param name="MaxOpenTickets">How many tickets an account may hold that are neither over nor taken back.</param>
    public sealed record TicketLimits(Decimal?  MaxKW            = null,
                                      Decimal?  MaxKWh           = null,
                                      UInt32?   MaxMinutes       = null,
                                      UInt32?   MaxValidityDays  = null,
                                      UInt32?   MaxOpenTickets   = null)
    {

        #region Data

        /// <summary>The highest power a limit may name: a megawatt.</summary>
        public const Decimal  HighestKW        = 1000m;

        /// <summary>The most energy a limit may name: a megawatt hour.</summary>
        public const Decimal  HighestKWh       = 1000m;

        /// <summary>The longest charge a limit may name: a day.</summary>
        public const UInt32   HighestMinutes   = 1440;

        /// <summary>The most open tickets a limit may name.</summary>
        public const UInt32   HighestOpen      = 1000;

        #endregion

        #region Properties

        /// <summary>
        /// Whether no limit is set.
        /// </summary>
        public Boolean IsEmpty
            => MaxKW is null && MaxKWh is null && MaxMinutes is null && MaxValidityDays is null && MaxOpenTickets is null;

        #endregion


        #region Over(Fallback)

        /// <summary>
        /// These limits, each one this does not set taken from the fallback:
        /// a driver's own limits over the EMSP's.
        /// </summary>
        public TicketLimits Over(TicketLimits? Fallback)

            => new (MaxKW            ?? Fallback?.MaxKW,
                    MaxKWh           ?? Fallback?.MaxKWh,
                    MaxMinutes       ?? Fallback?.MaxMinutes,
                    MaxValidityDays  ?? Fallback?.MaxValidityDays,
                    MaxOpenTickets   ?? Fallback?.MaxOpenTickets);

        #endregion

        #region (static) TryParse(JSON, Path, MaxValidityDays, out Limits, out Error)

        /// <summary>
        /// Limits as the configuration file or the web interface wrote them:
        /// {"maxKW", "maxKWh", "maxMinutes", "maxValidityDays", "maxOpenTickets"},
        /// each optional - or the sentence that says what is wrong.
        /// </summary>
        /// <param name="JSON">The object.</param>
        /// <param name="Path">Where it is, for the error.</param>
        /// <param name="HighestValidityDays">The longest a ticket may ever be good for.</param>
        /// <param name="Limits">The limits.</param>
        /// <param name="Error">What is wrong.</param>
        public static Boolean TryParse(JObject                                  JSON,
                                       String                                   Path,
                                       UInt32                                   HighestValidityDays,
                                       [NotNullWhen(true)]  out TicketLimits?   Limits,
                                       [NotNullWhen(false)] out String?         Error)
        {

            Limits = null;

            if (!TryDecimal(JSON, "maxKW",           Path, HighestKW,           out var kW,       out Error) ||
                !TryDecimal(JSON, "maxKWh",          Path, HighestKWh,          out var kWh,      out Error) ||
                !TryUInt32 (JSON, "maxMinutes",      Path, HighestMinutes,      out var minutes,  out Error) ||
                !TryUInt32 (JSON, "maxValidityDays", Path, HighestValidityDays, out var days,     out Error) ||
                !TryUInt32 (JSON, "maxOpenTickets",  Path, HighestOpen,         out var open,     out Error))
                return false;

            Limits = new TicketLimits(kW, kWh, minutes, days, open);
            return true;

        }

        private static Boolean TryDecimal(JObject JSON, String Name, String Path, Decimal Highest, out Decimal? Value, [NotNullWhen(false)] out String? Error)
        {

            Value = null;
            Error = null;

            if (!JSON.TryGetValue(Name, out var token) || token.Type == JTokenType.Null)
                return true;

            if (token.Type is not (JTokenType.Integer or JTokenType.Float))
            {
                Error = $"'{Path}.{Name}' must be a number.";
                return false;
            }

            var number = token.Value<Decimal>();

            if (number <= 0 || number > Highest)
            {
                Error = $"'{Path}.{Name}' must be more than 0 and at most {Highest.ToString(CultureInfo.InvariantCulture)}.";
                return false;
            }

            Value = number;
            return true;

        }

        private static Boolean TryUInt32(JObject JSON, String Name, String Path, UInt32 Highest, out UInt32? Value, [NotNullWhen(false)] out String? Error)
        {

            Value = null;
            Error = null;

            if (!JSON.TryGetValue(Name, out var token) || token.Type == JTokenType.Null)
                return true;

            if (token.Type != JTokenType.Integer)
            {
                Error = $"'{Path}.{Name}' must be a whole number.";
                return false;
            }

            var number = token.Value<Int64>();

            if (number < 1 || number > Highest)
            {
                Error = $"'{Path}.{Name}' must be between 1 and {Highest}.";
                return false;
            }

            Value = (UInt32) number;
            return true;

        }

        #endregion

        #region ToJSON()

        /// <summary>
        /// The limits that are set.
        /// </summary>
        public JObject ToJSON()
        {

            var json = new JObject();

            if (MaxKW.          HasValue) json.Add("maxKW",           MaxKW.          Value);
            if (MaxKWh.         HasValue) json.Add("maxKWh",          MaxKWh.         Value);
            if (MaxMinutes.     HasValue) json.Add("maxMinutes",      MaxMinutes.     Value);
            if (MaxValidityDays.HasValue) json.Add("maxValidityDays", MaxValidityDays.Value);
            if (MaxOpenTickets. HasValue) json.Add("maxOpenTickets",  MaxOpenTickets. Value);

            return json;

        }

        #endregion

    }


    /// <summary>
    /// What this EMSP keeps of a driver's account beside the account itself:
    /// where it stands, who decided that and why, the cards a suspension
    /// blocked, and the driver's own limits for charging tickets.
    /// </summary>
    /// <remarks>
    /// An account without a record is active: the accounts from before this
    /// record existed, and whoever looks after this EMSP.
    /// </remarks>
    /// <param name="Id">The account.</param>
    /// <param name="State">Where it stands.</param>
    /// <param name="Since">Since when.</param>
    /// <param name="DecidedBy">Who put it there, or null for the sign-up.</param>
    /// <param name="Reason">Why it was suspended, or null.</param>
    /// <param name="BlockedCards">The cards its suspension blocked, which letting it in again lets charge again.</param>
    /// <param name="Limits">Its own limits for charging tickets, over the EMSP's, or null.</param>
    public sealed record DriverAccount(String                 Id,
                                       DriverAccountState     State,
                                       DateTimeOffset         Since,
                                       String?                DecidedBy     = null,
                                       String?                Reason        = null,
                                       IReadOnlyList<String>? BlockedCards  = null,
                                       TicketLimits?          Limits        = null,
                                       Tickets.TicketConditions? Conditions = null)
    {

        #region (static) StateText(State)

        /// <summary>"pending", "active" or "suspended".</summary>
        public static String StateText(DriverAccountState State)
            => State.ToString().ToLowerInvariant();

        #endregion

        #region ToJSON()

        /// <summary>
        /// The record as the index writes it.
        /// </summary>
        public JObject ToJSON()
        {

            var json = new JObject(
                           new JProperty("id",         Id),
                           new JProperty("state",      StateText(State)),
                           new JProperty("since",      Since.ToString("o")),
                           new JProperty("decidedBy",  DecidedBy),
                           new JProperty("reason",     Reason)
                       );

            if (BlockedCards is { Count: > 0 })
                json.Add("blockedCards", new JArray(BlockedCards));

            if (Limits is { IsEmpty: false })
                json.Add("limits", Limits.ToJSON());

            if (Conditions is { IsEmpty: false })
                json.Add("conditions", Conditions.ToJSON());

            return json;

        }

        #endregion

        #region (static) TryParse(JSON, out Account, out Error)

        /// <summary>
        /// A record as the index wrote it.
        /// </summary>
        public static Boolean TryParse(JObject                                   JSON,
                                       [NotNullWhen(true)]  out DriverAccount?   Account,
                                       [NotNullWhen(false)] out String?          Error)
        {

            Account = null;

            var id = JSON.Value<String>("id");

            if (String.IsNullOrWhiteSpace(id))
            {
                Error = "An account has no id.";
                return false;
            }

            if (!Enum.TryParse<DriverAccountState>(JSON.Value<String>("state"), true, out var state) || !Enum.IsDefined(state))
            {
                Error = $"The account '{id}' has no state this EMSP knows: '{JSON.Value<String>("state")}'.";
                return false;
            }

            if (JSON.Value<String>("since") is not { Length: > 0 } sinceText ||
                !DateTimeOffset.TryParse(sinceText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var since))
            {
                Error = $"The account '{id}' says nothing of since when it is {JSON.Value<String>("state")}.";
                return false;
            }

            TicketLimits? limits = null;

            if (JSON["limits"] is JObject limitsJSON &&
                !TicketLimits.TryParse(limitsJSON, $"accounts.{id}.limits", UInt32.MaxValue, out limits, out Error))
                return false;

            Tickets.TicketConditions? conditions = null;

            if (JSON["conditions"] is JObject conditionsJSON &&
                !Tickets.TicketConditions.TryParse(conditionsJSON, $"accounts.{id}.conditions", out conditions, out Error))
                return false;

            Account = new DriverAccount(
                          id,
                          state,
                          since,
                          JSON.Value<String>("decidedBy"),
                          JSON.Value<String>("reason"),
                          (JSON["blockedCards"] as JArray)?.Values<String>().OfType<String>().ToArray(),
                          limits,
                          conditions
                      );

            Error = null;
            return true;

        }

        #endregion

    }


    /// <summary>
    /// Every driver's account record, between starts: one index, rewritten
    /// whole and atomically at every change - as the registry of the cards is.
    /// </summary>
    public sealed class DriverAccountRegistry
    {

        #region Data

        /// <summary>The directory beside the configuration file that holds the index.</summary>
        public const String  DirectoryName  = "drivers";

        /// <summary>The index file.</summary>
        public const String  IndexFileName  = "index.json";

        private readonly Dictionary<String, DriverAccount>  accounts      = new (StringComparer.OrdinalIgnoreCase);
        private readonly Lock                               registryLock  = new ();

        #endregion

        #region Properties

        /// <summary>Where the index lives.</summary>
        public String  Directory  { get; }

        /// <summary>The index.</summary>
        public String  IndexPath
            => Path.Combine(Directory, IndexFileName);

        /// <summary>Every record.</summary>
        public IReadOnlyList<DriverAccount>  All
        {
            get
            {
                lock (registryLock)
                    return [.. accounts.Values.OrderBy(account => account.Id, StringComparer.OrdinalIgnoreCase)];
            }
        }

        #endregion

        #region Constructor(s)

        /// <summary>
        /// The registry in the given directory, read.
        /// </summary>
        /// <exception cref="InvalidOperationException">When the index is there but cannot be read.</exception>
        public DriverAccountRegistry(String Directory)
        {

            this.Directory = Directory;

            System.IO.Directory.CreateDirectory(Directory);

            if (!File.Exists(IndexPath))
                return;

            JObject index;

            try
            {
                using var reader = new JsonTextReader(new StringReader(File.ReadAllText(IndexPath))) {
                                       DateParseHandling   = DateParseHandling.None,
                                       FloatParseHandling  = FloatParseHandling.Decimal
                                   };
                index = JObject.Load(reader);
            }
            catch (Exception e)
            {
                throw new InvalidOperationException($"The index of the drivers' accounts '{IndexPath}' could not be read: {e.Message} Repair or remove it and start again.", e);
            }

            foreach (var record in (index["accounts"] as JArray ?? []).OfType<JObject>())
            {

                if (!DriverAccount.TryParse(record, out var account, out var error))
                    throw new InvalidOperationException($"The index of the drivers' accounts '{IndexPath}' could not be read: {error} Repair or remove it and start again.");

                accounts[account.Id] = account;

            }

        }

        #endregion


        #region TryGet(Id, out Account)

        /// <summary>
        /// The record of the given account, when there is one.
        /// </summary>
        public Boolean TryGet(String                                  Id,
                              [NotNullWhen(true)] out DriverAccount?  Account)
        {
            lock (registryLock)
                return accounts.TryGetValue(Id, out Account);
        }

        #endregion

        #region TryPut(Existing, Changed, out Error, out NotSaved)

        /// <summary>
        /// A record as it is now, in place of the one it was - or the first
        /// one of an account, where Existing is null - where nothing else
        /// changed it in between.
        /// </summary>
        public Boolean TryPut(DriverAccount?                    Existing,
                              DriverAccount                     Changed,
                              [NotNullWhen(false)] out String?  Error,
                              out Boolean                       NotSaved)
        {

            NotSaved = false;

            lock (registryLock)
            {

                accounts.TryGetValue(Changed.Id, out var current);

                if (current != Existing)
                {
                    Error = $"The account '{Changed.Id}' was changed meanwhile. Reload and try again.";
                    return false;
                }

                accounts[Changed.Id] = Changed;

                if (!TryWriteIndex(out Error))
                {

                    if (Existing is null)
                        accounts.Remove(Changed.Id);
                    else
                        accounts[Changed.Id] = Existing;

                    NotSaved = true;
                    return false;

                }

                return true;

            }

        }

        #endregion

        #region TryRemove(Id, out Error)

        /// <summary>
        /// The record of an account that was deleted.
        /// </summary>
        public Boolean TryRemove(String                            Id,
                                 [NotNullWhen(false)] out String?  Error)
        {

            lock (registryLock)
            {

                if (!accounts.Remove(Id, out var existing))
                {
                    Error = null;
                    return true;
                }

                if (!TryWriteIndex(out Error))
                {
                    accounts[Id] = existing;
                    return false;
                }

                return true;

            }

        }

        #endregion


        #region (private) TryWriteIndex(out Error)

        private Boolean TryWriteIndex([NotNullWhen(false)] out String? Error)
        {

            var json       = new JObject(
                                 new JProperty("accounts", new JArray(
                                     accounts.Values.
                                              OrderBy(account => account.Id, StringComparer.OrdinalIgnoreCase).
                                              Select (account => account.ToJSON())
                                 ))
                             );

            var temporary  = IndexPath + ".new";

            try
            {
                File.WriteAllText(temporary, json.ToString());
                File.Move        (temporary, IndexPath, overwrite: true);
            }
            catch (Exception e)
            {
                Error = $"The index of the drivers' accounts '{IndexPath}' could not be written: {e.Message}";
                return false;
            }

            Error = null;
            return true;

        }

        #endregion

    }

}
