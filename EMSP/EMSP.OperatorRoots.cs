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

using Newtonsoft.Json.Linq;

using org.GraphDefined.Vanaheimr.Hermod.HTTP;

using cloud.charging.open.EMSP.OCPI;
using cloud.charging.open.EMSP.Tickets;

#endregion

namespace cloud.charging.open.EMSP
{

    /// <summary>
    /// The roots of the charge point operators this EMSP knows, handed out to
    /// the apps of its accounts: by them an app proves a station's challenge
    /// to be the CPO's, there and then, offline too (whitepaper
    /// ChargingTickets, sections 10.2, 10.5 and 13).
    /// </summary>
    /// <remarks>
    /// This EMSP learns a root where it learns of the CPO - its OCPI peering,
    /// or a roaming network that attests the CPO and its keys -, as a CPO
    /// learns this EMSP's ticket issuers. OCPI carries no roots yet, so
    /// whoever manages the roaming partners tells them. They are public keys;
    /// what the list tells is with whom this EMSP peers, and so it is given to
    /// the apps of its accounts alone. A root is believed until its notAfter,
    /// and not after.
    /// </remarks>
    public partial class EMSP
    {

        #region Properties

        /// <summary>The roots of the charge point operators this EMSP knows.</summary>
        public OperatorRootRegistry  OperatorRoots  { get; private set; } = default!;

        #endregion


        #region OperatorRootsJSON(IncludeOver)

        /// <summary>
        /// The roots as an app reads them, by charge point operator: those
        /// still believed - and, for whoever manages them, those over as well,
        /// apart.
        /// </summary>
        public JObject OperatorRootsJSON(Boolean IncludeOver)
        {

            var now   = DateTimeOffset.UtcNow;
            var all   = OperatorRoots.All;

            static JArray ByOperator(IEnumerable<OperatorRoot> Roots)

                => new (Roots.GroupBy  (root => root.CPO).
                              Select   (group => new JObject(
                                                     new JProperty("cpo",    group.Key),
                                                     new JProperty("roots",  new JArray(group.Select(root => root.ToAppJSON())))
                                                 )));

            var json  = new JObject(
                            new JProperty("operators", ByOperator(all.Where(root => root.IsValid(now))))
                        );

            if (IncludeOver)
                json.Add("over", ByOperator(all.Where(root => !root.IsValid(now))));

            return json;

        }

        #endregion

        #region AddOperatorRootAsync(User, CPO, PEM)

        /// <summary>
        /// A root of a charge point operator, told by whoever manages the
        /// roaming partners: one certificate of an authority, in PEM.
        /// </summary>
        public Task<OCPIOperationResult> AddOperatorRootAsync(IUser    User,
                                                              String?  CPO,
                                                              String?  PEM)
        {

            if (!OperatorRoot.TryRead(CPO, PEM, DateTimeOffset.UtcNow, User.Id.ToString(), out var root, out var error))
                return Task.FromResult(OCPIOperationResult.Failed(error));

            if (!OperatorRoots.TryAdd(root, out var added, out error))
            {
                Log.Error(error, "tickets", "pki");
                return Task.FromResult(OCPIOperationResult.Failed(error, NotSaved: true));
            }

            if (!added)
                return Task.FromResult(OCPIOperationResult.Ok($"{root.CPO} holds the root {root.KeyId} already.", OperatorRootsJSON(true)));

            Log.Info($"'{User.Id}' added the root {root.KeyId} ({root.Subject}, until {root.NotAfter:o}) of the charge point operator {root.CPO}.", "tickets", "pki");

            return Task.FromResult(OCPIOperationResult.Ok($"The root {root.KeyId} of {root.CPO} is handed out to the apps until {root.NotAfter:yyyy-MM-dd}.", OperatorRootsJSON(true)));

        }

        #endregion

        #region RemoveOperatorRootAsync(User, CPO, KeyId)

        /// <summary>
        /// A root of a charge point operator forgotten: the apps no longer get
        /// it, though those that hold it believe it until they read the list
        /// again.
        /// </summary>
        public Task<OCPIOperationResult> RemoveOperatorRootAsync(IUser   User,
                                                                 String  CPO,
                                                                 String  KeyId)
        {

            if (!OperatorRoots.TryRemove(CPO, KeyId, out var root, out var error))
            {

                if (error is null)
                    return Task.FromResult(OCPIOperationResult.Failed($"{CPO} has no root {KeyId}."));

                Log.Error(error, "tickets", "pki");
                return Task.FromResult(OCPIOperationResult.Failed(error, NotSaved: true));

            }

            Log.Info($"'{User.Id}' removed the root {root!.KeyId} ({root.Subject}) of the charge point operator {root.CPO}.", "tickets", "pki");

            return Task.FromResult(OCPIOperationResult.Ok($"The root {root.KeyId} of {root.CPO} is no longer handed out.", OperatorRootsJSON(true)));

        }

        #endregion

        #region (private) ForgetRootsOfAPartnerGone(Party)

        /// <summary>
        /// The roots of a charge point operator this EMSP no longer peers
        /// with, forgotten as its last roaming partner entry goes - on any
        /// OCPI version: the apps are given the roots of the CPOs this EMSP
        /// peers with (whitepaper ChargingTickets, section 13). What this
        /// says for the answer to the removal; null where nothing was
        /// forgotten.
        /// </summary>
        private String? ForgetRootsOfAPartnerGone(RemotePartySummary Party)
        {

            if (Party.Role != protocols.OCPI.Role.CPO)
                return null;

            if (OCPIVersions.SelectMany(version => version.RemoteParties).
                             Any(other => other.Role        == protocols.OCPI.Role.CPO &&
                                          other.CountryCode == Party.CountryCode       &&
                                          other.PartyId     == Party.PartyId))
                return null;

            var cpo = $"{Party.CountryCode}*{Party.PartyId}".ToUpperInvariant();

            if (!OperatorRoots.TryRemoveAllOf(cpo, out var removed, out var error))
            {
                Log.Error($"The roaming partner {cpo} is gone, but its roots are still handed out to the apps: {error}", "tickets", "pki", "ocpi");
                return $"Its roots are still handed out to the apps: {error}";
            }

            if (removed.Count == 0)
                return null;

            Log.Notice($"The roaming partner {cpo} is gone, and with it its {removed.Count} root(s) {String.Join(", ", removed.Select(root => root.KeyId))}: the apps are no longer given them.", "tickets", "pki", "ocpi");

            return $"Its {removed.Count} root(s) are no longer handed out to the apps.";

        }

        #endregion

    }

}
