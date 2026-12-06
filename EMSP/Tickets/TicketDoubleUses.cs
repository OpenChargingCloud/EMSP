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

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

#endregion

namespace cloud.charging.open.EMSP.Tickets
{

    /// <summary>
    /// A charging ticket started on twice, as this EMSP learned of it: from
    /// two charge detail records naming the ticket's id, or from a CSMS that
    /// saw it in the transactions of two of its stations - and what this EMSP
    /// did about it.
    /// </summary>
    /// <param name="TicketId">The ticket, as this EMSP names it: its id in hex, upper case.</param>
    /// <param name="Owner">Whose ticket it is.</param>
    /// <param name="Source">"cdr" or "csms".</param>
    /// <param name="Partner">The roaming partner the CDRs or the report came from, where one did.</param>
    /// <param name="At">When this EMSP learned of it.</param>
    /// <param name="Revoked">The ids of the account's tickets it took back for it.</param>
    /// <param name="Uses">The uses, as the CDRs or the report say them.</param>
    public sealed record TicketDoubleUse(String                 TicketId,
                                         String                 Owner,
                                         String                 Source,
                                         String?                Partner,
                                         DateTimeOffset         At,
                                         IReadOnlyList<String>  Revoked,
                                         JArray                 Uses)
    {

        /// <summary>"cdr": two charge detail records named the ticket.</summary>
        public const String FromCDRs  = "cdr";

        /// <summary>"csms": a CSMS reported it.</summary>
        public const String FromCSMS  = "csms";

        /// <summary>The record as the web interface reads it, and as the log writes it.</summary>
        public JObject ToJSON()
        {

            var json = new JObject(
                           new JProperty("ticketId",  TicketId),
                           new JProperty("owner",     Owner),
                           new JProperty("source",    Source),
                           new JProperty("at",        At.ToString("o")),
                           new JProperty("revoked",   new JArray(Revoked)),
                           new JProperty("uses",      Uses)
                       );

            if (Partner is not null)
                json.Add("partner", Partner);

            return json;

        }

        /// <summary>A record as the log wrote it.</summary>
        public static Boolean TryParse(JObject                                     JSON,
                                       [NotNullWhen(true)]  out TicketDoubleUse?   DoubleUse,
                                       [NotNullWhen(false)] out String?            Error)
        {

            DoubleUse = null;

            if (JSON.Value<String>("ticketId") is not { Length: > 0 } ticketId ||
                JSON.Value<String>("owner")    is not { Length: > 0 } owner    ||
                JSON.Value<String>("source")   is not { Length: > 0 } source   ||
                !DateTimeOffset.TryParse(JSON.Value<String>("at"), out var at))
            {
                Error = "A double use names its ticket, its owner, where it was learned of and when.";
                return false;
            }

            DoubleUse  = new TicketDoubleUse(ticketId,
                                             owner,
                                             source,
                                             JSON.Value<String>("partner"),
                                             at,
                                             [.. (JSON["revoked"] as JArray ?? []).Values<String>().OfType<String>()],
                                             JSON["uses"] as JArray ?? []);
            Error      = null;
            return true;

        }

    }


    /// <summary>
    /// The double uses of charging tickets this EMSP learned of, one line of
    /// JSON each, appended: what it took back for them is written down where
    /// the tickets are; this is the why.
    /// </summary>
    public sealed class TicketDoubleUseLog
    {

        public const String  FileName  = "doubleUses.jsonl";

        private readonly List<TicketDoubleUse>  doubleUses  = [];
        private readonly Lock                   logLock     = new ();

        /// <summary>Where the log lies.</summary>
        public String  Directory  { get; }

        public String  FilePath
            => Path.Combine(Directory, FileName);

        /// <summary>Every double use, the newest first.</summary>
        public IReadOnlyList<TicketDoubleUse>  All
        {
            get
            {
                lock (logLock)
                    return [.. doubleUses.OrderByDescending(doubleUse => doubleUse.At)];
            }
        }

        /// <summary>
        /// The log in the given directory, read.
        /// </summary>
        /// <exception cref="InvalidOperationException">When the log is there but a line of it cannot be read.</exception>
        public TicketDoubleUseLog(String Directory)
        {

            this.Directory = Directory;

            System.IO.Directory.CreateDirectory(Directory);

            if (!File.Exists(FilePath))
                return;

            var number = 0;

            foreach (var line in File.ReadAllLines(FilePath))
            {

                number++;

                if (String.IsNullOrWhiteSpace(line))
                    continue;

                try
                {

                    using var reader = new JsonTextReader(new StringReader(line)) { DateParseHandling = DateParseHandling.None };

                    if (!TicketDoubleUse.TryParse(JObject.Load(reader), out var doubleUse, out var error))
                        throw new InvalidOperationException(error);

                    doubleUses.Add(doubleUse);

                }
                catch (Exception e)
                {
                    throw new InvalidOperationException($"Line {number} of the double uses of charging tickets '{FilePath}' could not be read: {e.Message} Repair or remove it and start again.", e);
                }

            }

        }

        /// <summary>
        /// A double use written down - or, where the log cannot be written,
        /// kept until the next start and the error said.
        /// </summary>
        public Boolean TryAdd(TicketDoubleUse                    DoubleUse,
                              [NotNullWhen(false)] out String?   Error)
        {

            lock (logLock)
            {

                doubleUses.Add(DoubleUse);

                try
                {
                    File.AppendAllText(FilePath, DoubleUse.ToJSON().ToString(Formatting.None) + "\n");
                    Error = null;
                    return true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Error = e.Message;
                    return false;
                }

            }

        }

    }

}
