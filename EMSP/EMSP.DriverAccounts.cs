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

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.Hermod.HTTP;

using cloud.charging.open.EMSP.Configuration;
using cloud.charging.open.EMSP.Drivers;

using TicketLimits = cloud.charging.open.EMSP.Drivers.TicketLimits;
using cloud.charging.open.EMSP.OCPI;

using cloud.charging.open.protocols.WWCP.Node;
using cloud.charging.open.protocols.WWCP.Node.Logging;

#endregion

namespace cloud.charging.open.EMSP
{

    /// <summary>
    /// The drivers' accounts as this EMSP sees them: let in or waiting,
    /// suspended or not, and each one's limits for charging tickets.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Where the configuration says so ("contracts": {"approveDrivers": true}),
    /// an account that signs up waits for the operator. Until it is let in it
    /// may sign in and look, and bring no card, ask for no key, ticket or
    /// contract, and start nothing. Otherwise it is let in the moment it
    /// signs up, as before.
    /// </para>
    /// <para>
    /// The operator may suspend an account that was let in: its cards are
    /// blocked, every ticket it holds is taken back, and it may do nothing
    /// new until it is let in again - which lets the cards the suspension
    /// blocked charge again, and the tickets stay taken back.
    /// </para>
    /// </remarks>
    public partial class EMSP
    {

        #region Properties

        /// <summary>
        /// What this EMSP keeps of the drivers' accounts.
        /// </summary>
        public DriverAccountRegistry  DriverAccounts  { get; private set; } = default!;

        /// <summary>
        /// Whether an account that signed up waits for the operator.
        /// </summary>
        public Boolean                ApproveDrivers
            => contractSettings.ApproveDrivers ?? ContractsConfiguration.DefaultApproveDrivers;

        /// <summary>
        /// The most a charging ticket may promise where a driver has no limits
        /// of their own: the configuration's, and the longest a ticket may ever
        /// be good for.
        /// </summary>
        public TicketLimits           DefaultTicketLimits
            => (contractSettings.TicketLimits ?? new TicketLimits()).Over(new TicketLimits(MaxValidityDays: (UInt32) MaxTicketValidity.TotalDays));

        /// <summary>
        /// Where every charging ticket has to say it may be used, where a
        /// driver has no conditions of their own: the configuration's.
        /// </summary>
        public TicketConditions DefaultTicketConditions
            => contractSettings.TicketConditions ?? new TicketConditions();

        /// <summary>
        /// Whether a request for a ticket of version 1, without conditions,
        /// is still signed.
        /// </summary>
        public Boolean                AcceptTicketsV1
            => contractSettings.AcceptTicketsV1 ?? ContractsConfiguration.DefaultAcceptTicketsV1;

        /// <summary>
        /// The algorithms an account key and a ticket key may be of, the
        /// first what this EMSP's own keys are made of.
        /// </summary>
        public IReadOnlyList<COSEAlgorithm> SignatureAlgorithms
            => contractSettings.SignatureAlgorithms ?? ContractsConfiguration.DefaultSignatureAlgorithms;

        #endregion


        #region (private) BuildDriverAccounts()

        /// <summary>
        /// The registry of the drivers' accounts, read or made, beside the
        /// configuration file.
        /// </summary>
        private void BuildDriverAccounts()
        {

            var directory = Path.Combine(Path.GetDirectoryName(ConfigFile.Path) ?? ".", DriverAccountRegistry.DirectoryName);

            OwnerOnly.Directory(directory, problem => Log.Warning(problem, "drivers", "security"));

            DriverAccounts = new DriverAccountRegistry(directory);

            var waiting = DriverAccounts.All.Count(account => account.State == DriverAccountState.Pending);

            Log.Info(
                $"{DriverAccounts.All.Count} driver account record(s) in '{DriverAccounts.Directory}'" +
                (waiting > 0 ? $", {waiting} of them waiting to be let in" : "") +
                (ApproveDrivers ? "; an account that signs up waits for the operator." : "; an account that signs up is let in at once."),
                "drivers"
            );

        }

        #endregion


        #region AccountStateOf(Owner)

        /// <summary>
        /// Where an account stands: an account without a record is active.
        /// </summary>
        public DriverAccountState AccountStateOf(String Owner)

            => DriverAccounts.TryGet(Owner, out var account)
                   ? account.State
                   : DriverAccountState.Active;

        #endregion

        #region WhyNotActive(Owner)

        /// <summary>
        /// Why an account may bring nothing, ask for nothing and start nothing -
        /// or null, where it may.
        /// </summary>
        public String? WhyNotActive(String Owner)
        {

            if (!DriverAccounts.TryGet(Owner, out var account))
                return null;

            return account.State switch {
                       DriverAccountState.Pending    => "Your account waits for the operator of this EMSP to let it in.",
                       DriverAccountState.Suspended  => $"Your account is suspended{(account.Reason is not null ? $": {account.Reason}" : ".")} Ask the operator of this EMSP.",
                       _                             => null
                   };

        }

        #endregion

        #region TicketLimitsOf(Owner)

        /// <summary>
        /// The most a charging ticket of this account may promise: its own
        /// limits over the EMSP's.
        /// </summary>
        public TicketLimits TicketLimitsOf(String Owner)

            => DriverAccounts.TryGet(Owner, out var account) && account.Limits is not null
                   ? account.Limits.Over(DefaultTicketLimits)
                   : DefaultTicketLimits;

        #endregion

        #region TicketConditionsOf(Owner)

        /// <summary>
        /// Where the tickets of the given account have to say they may be
        /// used: its own conditions, and where it has none of one, this
        /// EMSP's.
        /// </summary>
        public TicketConditions TicketConditionsOf(String Owner)

            => DriverAccounts.TryGet(Owner, out var account) && account.Conditions is not null
                   ? account.Conditions.Over(DefaultTicketConditions)
                   : DefaultTicketConditions;

        #endregion

        #region (private) RecordSignUp(User)

        /// <summary>
        /// The record of an account that just signed up: waiting, or let in.
        /// </summary>
        /// <returns>Null where it was written, otherwise why not.</returns>
        private String? RecordSignUp(IUser User)
        {

            DriverAccounts.TryGet(User.Id.ToString(), out var existing);

            var record = new DriverAccount(
                             User.Id.ToString(),
                             ApproveDrivers ? DriverAccountState.Pending : DriverAccountState.Active,
                             TimeProvider.GetUtcNow()
                         );

            if (!DriverAccounts.TryPut(existing, record, out var error, out _))
            {
                Log.Error($"'{User.Id}' signed up, and the record of the account could not be written: {error}", "drivers");
                return ApproveDrivers
                           ? "The account was made, but this EMSP could not note that it waits to be let in. Ask its operator."
                           : null;
            }

            if (ApproveDrivers)
                Log.Notice($"'{User.Id}' signed up and waits to be let in.", "drivers");

            return null;

        }

        #endregion


        #region IsDriver(User)

        /// <summary>
        /// Whether an account is a driver's and nobody else's: the driver role
        /// and no other.
        /// </summary>
        public Boolean IsDriver(IUser User)
        {
            var roles = RolesOf(User);
            return roles.Count > 0 && roles.All(role => role.Name == EMSPAccess.Driver.Name);
        }

        #endregion

        #region DriversJSON()

        /// <summary>
        /// Every driver's account as the operator's page reads it: where it
        /// stands, what it brought and holds, and its limits.
        /// </summary>
        public JObject DriversJSON()
        {

            var now      = TimeProvider.GetUtcNow();
            var drivers  = ExtAPI.Users.
                                  Where  (user => IsDriver(user) || DriverAccounts.TryGet(user.Id.ToString(), out _)).
                                  OrderBy(user => user.Id.ToString(), StringComparer.OrdinalIgnoreCase).
                                  ToArray();

            return new JObject(
                       new JProperty("approveDrivers",  ApproveDrivers),
                       new JProperty("limits",          DefaultTicketLimits.ToJSON()),
                       new JProperty("conditions",      DefaultTicketConditions.ToJSON()),
                       new JProperty("waiting",         drivers.Count(user => AccountStateOf(user.Id.ToString()) == DriverAccountState.Pending)),
                       new JProperty("drivers",         new JArray(drivers.Select(user => DriverJSON(user, now))))
                   );

        }

        #endregion

        #region DriverJSON(User, Now)

        /// <summary>
        /// One account: where it stands, since when and why, and what it holds.
        /// </summary>
        public JObject DriverJSON(IUser User, DateTimeOffset Now)
        {

            var id      = User.Id.ToString();
            DriverAccounts.TryGet(id, out var account);
            var cards   = Cards.OfOwner(id);

            return new JObject(
                       new JProperty("id",           id),
                       new JProperty("email",        User.EMail.Address.ToString()),
                       new JProperty("createdAt",    User.CreatedAt.ToString("o")),
                       new JProperty("state",        DriverAccount.StateText(account?.State ?? DriverAccountState.Active)),
                       new JProperty("since",        account?.Since.ToString("o")),
                       new JProperty("decidedBy",    account?.DecidedBy),
                       new JProperty("reason",       account?.Reason),
                       new JProperty("cards",        cards.Count(card => card.HasToken)),
                       new JProperty("cardsWaiting", cards.Count(card => card.State == DriverCardState.Requested)),
                       new JProperty("accountKeys",  AccountCertificates.OfOwner(id).Count(certificate => certificate.IsValid(Now))),
                       new JProperty("tickets",      IssuedTickets.OfOwner(id).Count(ticket => ticket.IsOpen(Now))),
                       new JProperty("ownLimits",    account?.Limits?.ToJSON()),
                       new JProperty("limits",       TicketLimitsOf(id).ToJSON()),
                       new JProperty("ownConditions", account?.Conditions?.ToJSON()),
                       new JProperty("conditions",   TicketConditionsOf(id).ToJSON())
                   );

        }

        #endregion

        #region OwnAccountJSON(Owner)

        /// <summary>
        /// What a driver's own pages show of the account: where it stands and
        /// why, and the limits of its tickets.
        /// </summary>
        public JObject OwnAccountJSON(String Owner)
        {

            DriverAccounts.TryGet(Owner, out var account);

            return new JObject(
                       new JProperty("state",   DriverAccount.StateText(account?.State ?? DriverAccountState.Active)),
                       new JProperty("reason",  account?.Reason),
                       new JProperty("message", WhyNotActive(Owner)),
                       new JProperty("limits",  TicketLimitsOf(Owner).ToJSON()),
                       new JProperty("conditions", TicketConditionsOf(Owner).ToJSON())
                   );

        }

        #endregion


        #region ActivateDriverAsync(Id, By)

        /// <summary>
        /// The operator letting an account in - one that waits, or one that was
        /// suspended, whose cards the suspension blocked charge again.
        /// </summary>
        public async Task<OCPIOperationResult> ActivateDriverAsync(String  Id,
                                                                   IUser   By)
        {

            if (!DriverAccounts.TryGet(Id, out var account) || account.State == DriverAccountState.Active)
                return OCPIOperationResult.Failed($"The account '{Id}' is let in already.");

            var unblocked = new List<String>();

            foreach (var uid in account.BlockedCards ?? [])
            {

                if (!Cards.TryGet(uid, out var card) || card.State != DriverCardState.Blocked)
                    continue;

                var result = await SetCardBlockedAsync(card, false, By);

                if (!result.Success)
                    Log.Warning($"'{By.Id}' let the account '{Id}' in again, and its card {uid} could not be let charge again: {result.Message}", "drivers", "cards");
                else
                    unblocked.Add(uid);

            }

            var active = account with {
                             State         = DriverAccountState.Active,
                             Since         = TimeProvider.GetUtcNow(),
                             DecidedBy     = By.Id.ToString(),
                             Reason        = null,
                             BlockedCards  = null
                         };

            if (!DriverAccounts.TryPut(account, active, out var error, out var notSaved))
                return notSaved
                           ? OCPIOperationResult.Failed($"The account '{Id}' was not let in: this EMSP could not write that down.", NotSaved: true)
                           : OCPIOperationResult.Failed(error);

            Log.Notice($"'{By.Id}' let the account '{Id}' in{(unblocked.Count > 0 ? $"; its card(s) {String.Join(", ", unblocked)} charge again" : "")}.", "drivers");

            return OCPIOperationResult.Ok(
                       unblocked.Count > 0
                           ? $"The account '{Id}' is let in, and {unblocked.Count} card(s) its suspension blocked charge again."
                           : $"The account '{Id}' is let in."
                   );

        }

        #endregion

        #region SuspendDriverAsync(Id, By, Reason)

        /// <summary>
        /// The operator suspending an account: its cards that charge blocked,
        /// every ticket it holds taken back, and nothing new until it is let in
        /// again. An account that waits is turned down the same way.
        /// </summary>
        public async Task<OCPIOperationResult> SuspendDriverAsync(String   Id,
                                                                  IUser    By,
                                                                  String?  Reason)
        {

            if (String.Equals(Id, By.Id.ToString(), StringComparison.OrdinalIgnoreCase))
                return OCPIOperationResult.Failed("Nobody suspends their own account.");

            if (!User_Id.TryParse(Id, out var userId) || !ExtAPI.TryGetUser(userId, out var user) || !IsDriver(user))
                return OCPIOperationResult.Failed($"There is no driver '{Id}': an account that looks after this EMSP is not suspended here.");

            DriverAccounts.TryGet(Id, out var account);

            if (account?.State == DriverAccountState.Suspended)
                return OCPIOperationResult.Failed($"The account '{Id}' is suspended already.");

            var reason   = Reason?.Trim() is { Length: > 0 } trimmed
                               ? trimmed.Length > 200 ? trimmed[..200] : trimmed
                               : null;

            if (reason is not null && reason.Any(Char.IsControl))
                return OCPIOperationResult.Failed("A reason is one line of text.");

            var blocked  = new List<String>();

            foreach (var card in Cards.OfOwner(Id).Where(card => card.State == DriverCardState.Active))
            {

                var result = await SetCardBlockedAsync(card, true, By);

                if (!result.Success)
                {

                    foreach (var uid in blocked)
                        if (Cards.TryGet(uid, out var again))
                            await SetCardBlockedAsync(again, false, By);

                    return OCPIOperationResult.Failed($"The account '{Id}' was not suspended: {result.Message}", result.NotSaved);

                }

                blocked.Add(card.UID);

            }

            var suspended = new DriverAccount(
                                Id,
                                DriverAccountState.Suspended,
                                TimeProvider.GetUtcNow(),
                                By.Id.ToString(),
                                reason,
                                [.. blocked],
                                account?.Limits,
                                account?.Conditions
                            );

            if (!DriverAccounts.TryPut(account, suspended, out var error, out var notSaved))
            {

                foreach (var uid in blocked)
                    if (Cards.TryGet(uid, out var again))
                        await SetCardBlockedAsync(again, false, By);

                return notSaved
                           ? OCPIOperationResult.Failed($"The account '{Id}' was not suspended: this EMSP could not write that down.", NotSaved: true)
                           : OCPIOperationResult.Failed(error);

            }

            var revoked = 0;

            foreach (var ticket in IssuedTickets.OfOwner(Id).Where(ticket => ticket.IsOpen(TimeProvider.GetUtcNow())))
                if ((await RevokeTicketAsync(ticket.Id, By)).Success)
                    revoked++;

            Log.Notice($"'{By.Id}' suspended the account '{Id}'{(reason is not null ? $" ({reason})" : "")}: {blocked.Count} card(s) blocked, {revoked} ticket(s) taken back.", "drivers");

            return OCPIOperationResult.Ok($"The account '{Id}' is suspended: {blocked.Count} card(s) blocked, {revoked} ticket(s) taken back.");

        }

        #endregion

        #region SetDriverLimitsAsync(Id, By, Limits)

        /// <summary>
        /// The operator setting an account's own limits for charging tickets,
        /// or taking them away with null or none set. They count for the
        /// tickets asked for from now on.
        /// </summary>
        public Task<OCPIOperationResult> SetDriverLimitsAsync(String         Id,
                                                              IUser          By,
                                                              TicketLimits?  Limits)
        {

            if (!User_Id.TryParse(Id, out var userId) || !ExtAPI.TryGetUser(userId, out var user) || !IsDriver(user))
                return Task.FromResult(OCPIOperationResult.Failed($"There is no driver '{Id}'."));

            DriverAccounts.TryGet(Id, out var account);

            var limits   = Limits is { IsEmpty: false } ? Limits : null;

            var changed  = account is not null
                               ? account with { Limits = limits }
                               : new DriverAccount(Id, DriverAccountState.Active, TimeProvider.GetUtcNow(), Limits: limits);

            if (!DriverAccounts.TryPut(account, changed, out var error, out var notSaved))
                return Task.FromResult(
                           notSaved
                               ? OCPIOperationResult.Failed($"The limits of '{Id}' are as they were: this EMSP could not write them down.", NotSaved: true)
                               : OCPIOperationResult.Failed(error)
                       );

            Log.Notice($"'{By.Id}' set the ticket limits of '{Id}' to {(limits is null ? "this EMSP's" : limits.ToJSON().ToString(Newtonsoft.Json.Formatting.None))}.", "drivers", "tickets");

            return Task.FromResult(
                       OCPIOperationResult.Ok(
                           limits is null
                               ? $"'{Id}' has this EMSP's limits for charging tickets."
                               : $"'{Id}' has limits of their own for charging tickets."
                       )
                   );

        }

        #endregion

        #region SetDriverConditionsAsync(Id, By, Conditions)

        /// <summary>
        /// The operator setting where an account's charging tickets have to say
        /// they may be used, or taking that away with null or none set. They
        /// count for the tickets asked for from now on.
        /// </summary>
        public Task<OCPIOperationResult> SetDriverConditionsAsync(String                     Id,
                                                                  IUser                      By,
                                                                  TicketConditions?  Conditions)
        {

            if (!User_Id.TryParse(Id, out var userId) || !ExtAPI.TryGetUser(userId, out var user) || !IsDriver(user))
                return Task.FromResult(OCPIOperationResult.Failed($"There is no driver '{Id}'."));

            DriverAccounts.TryGet(Id, out var account);

            var conditions  = Conditions is { IsEmpty: false } ? Conditions : null;

            var changed     = account is not null
                                  ? account with { Conditions = conditions }
                                  : new DriverAccount(Id, DriverAccountState.Active, TimeProvider.GetUtcNow(), Conditions: conditions);

            if (!DriverAccounts.TryPut(account, changed, out var error, out var notSaved))
                return Task.FromResult(
                           notSaved
                               ? OCPIOperationResult.Failed($"The ticket conditions of '{Id}' are as they were: this EMSP could not write them down.", NotSaved: true)
                               : OCPIOperationResult.Failed(error)
                       );

            Log.Notice($"'{By.Id}' set the ticket conditions of '{Id}' to {(conditions is null ? "this EMSP's" : conditions.ToJSON().ToString(Newtonsoft.Json.Formatting.None))}.", "drivers", "tickets");

            return Task.FromResult(
                       OCPIOperationResult.Ok(
                           conditions is null
                               ? $"The tickets of '{Id}' have to say what this EMSP asks of every ticket."
                               : $"The tickets of '{Id}' have to say conditions of their own."
                       )
                   );

        }

        #endregion

    }

}
