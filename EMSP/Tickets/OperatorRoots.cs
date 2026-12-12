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
using System.Text;
using System.Text.RegularExpressions;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Org.BouncyCastle.X509;

#endregion

namespace cloud.charging.open.EMSP.Tickets
{

    /// <summary>
    /// A root of a charge point operator: a certificate its stations' keys
    /// are certified up to, by which a driver's app proves a station's
    /// challenge to be the CPO's - offline too (whitepaper ChargingTickets,
    /// sections 10.2 and 10.5).
    /// </summary>
    /// <param name="CPO">The charge point operator, as "DE*GEF".</param>
    /// <param name="KeyId">The SHA-256 of the certificate, in hex, upper case.</param>
    /// <param name="Subject">Whom the certificate names.</param>
    /// <param name="NotAfter">Until when the root is believed, and not after.</param>
    /// <param name="PEM">The certificate.</param>
    /// <param name="AddedAt">When this EMSP learned of it.</param>
    /// <param name="AddedBy">Who told it.</param>
    public sealed record OperatorRoot(String          CPO,
                                      String          KeyId,
                                      String          Subject,
                                      DateTimeOffset  NotAfter,
                                      String          PEM,
                                      DateTimeOffset  AddedAt,
                                      String          AddedBy)
    {

        #region Data

        /// <summary>A charge point operator: its country and its party, as "DE*GEF".</summary>
        public static readonly Regex  CPOPattern  = new ("^[A-Z]{2}\\*[A-Z0-9]{3}$", RegexOptions.Compiled);

        #endregion


        /// <summary>Whether the root is still believed.</summary>
        public Boolean IsValid(DateTimeOffset Now)
            => Now <= NotAfter;

        #region ToAppJSON() / ToJSON()

        /// <summary>
        /// The root as an app reads it: its kid, until when it is believed,
        /// and the certificate.
        /// </summary>
        public JObject ToAppJSON()

            => new (
                   new JProperty("kid",       KeyId),
                   new JProperty("subject",   Subject),
                   new JProperty("notAfter",  NotAfter.ToString("o")),
                   new JProperty("pem",       PEM)
               );

        /// <summary>The root as the index writes it.</summary>
        public JObject ToJSON()

            => new (
                   new JProperty("cpo",       CPO),
                   new JProperty("kid",       KeyId),
                   new JProperty("subject",   Subject),
                   new JProperty("notAfter",  NotAfter.ToString("o")),
                   new JProperty("pem",       PEM),
                   new JProperty("addedAt",   AddedAt.ToString("o")),
                   new JProperty("addedBy",   AddedBy)
               );

        #endregion

        #region TryRead(CPO, PEM, AddedAt, AddedBy, out Root, out Error)

        /// <summary>
        /// A root from its certificate: one certificate in PEM, of an
        /// authority, of any algorithm - its kid the SHA-256 of it, as the
        /// ticket issuers' kids are.
        /// </summary>
        public static Boolean TryRead(String?                                   CPO,
                                      String?                                   PEM,
                                      DateTimeOffset                            AddedAt,
                                      String                                    AddedBy,
                                      [NotNullWhen(true)]  out OperatorRoot?    Root,
                                      [NotNullWhen(false)] out String?          Error)
        {

            Root = null;

            var cpo = CPO?.Trim().ToUpperInvariant() ?? "";

            if (!CPOPattern.IsMatch(cpo))
            {
                Error = "A 'cpo' is required: the charge point operator, its country and its party, as \"DE*GEF\".";
                return false;
            }

            if (String.IsNullOrWhiteSpace(PEM) || !PEM.Contains("-----BEGIN CERTIFICATE-----"))
            {
                Error = "A 'pem' is required: the root's certificate, in PEM.";
                return false;
            }

            X509Certificate[] certificates;

            try
            {
                certificates = [.. new X509CertificateParser().ReadCertificates(Encoding.ASCII.GetBytes(PEM))];
            }
            catch (Exception e)
            {
                Error = $"The 'pem' is no certificate this EMSP can read: {e.Message}";
                return false;
            }

            if (certificates.Length != 1)
            {
                Error = $"The 'pem' is one certificate, the root, and holds {certificates.Length}.";
                return false;
            }

            var certificate = certificates[0];

            if (certificate.GetBasicConstraints() < 0)
            {
                Error = "The certificate is of no authority: a root certifies the keys of the stations, and is a CA.";
                return false;
            }

            var notAfter = new DateTimeOffset(DateTime.SpecifyKind(certificate.NotAfter, DateTimeKind.Utc));

            if (notAfter < AddedAt)
            {
                Error = $"The certificate was over on {notAfter:o}.";
                return false;
            }

            var der  = certificate.GetEncoded();

            Root     = new OperatorRoot(cpo,
                                        Convert.ToHexString(SHA256.HashData(der)),
                                        certificate.SubjectDN.ToString(),
                                        notAfter,
                                        "-----BEGIN CERTIFICATE-----\n" +
                                        Convert.ToBase64String(der, Base64FormattingOptions.InsertLineBreaks).Replace("\r\n", "\n") +
                                        "\n-----END CERTIFICATE-----\n",
                                        AddedAt,
                                        AddedBy);
            Error    = null;
            return true;

        }

        #endregion

        #region TryParse(JSON, out Root, out Error)

        /// <summary>A root as the index wrote it.</summary>
        public static Boolean TryParse(JObject                                   JSON,
                                       [NotNullWhen(true)]  out OperatorRoot?    Root,
                                       [NotNullWhen(false)] out String?          Error)
        {

            Root = null;

            if (JSON.Value<String>("cpo")     is not { Length: > 0 } cpo     ||
                JSON.Value<String>("kid")     is not { Length: > 0 } kid     ||
                JSON.Value<String>("pem")     is not { Length: > 0 } pem     ||
                !DateTimeOffset.TryParse(JSON.Value<String>("notAfter"), out var notAfter) ||
                !DateTimeOffset.TryParse(JSON.Value<String>("addedAt"),  out var addedAt))
            {
                Error = "A root names its charge point operator, its kid, its certificate, until when it is believed and when it was added.";
                return false;
            }

            Root   = new OperatorRoot(cpo,
                                      kid,
                                      JSON.Value<String>("subject") ?? "",
                                      notAfter,
                                      pem,
                                      addedAt,
                                      JSON.Value<String>("addedBy") ?? "");
            Error  = null;
            return true;

        }

        #endregion

    }


    /// <summary>
    /// The roots of the charge point operators this EMSP knows, in one index
    /// file: learned where this EMSP learns of the CPO - its OCPI peering, or
    /// a roaming network that attests the CPO and its keys -, as a CPO learns
    /// this EMSP's ticket issuers.
    /// </summary>
    public sealed class OperatorRootRegistry
    {

        #region Data

        /// <summary>The index file.</summary>
        public const String  IndexFileName  = "roots.json";

        private readonly List<OperatorRoot>  roots         = [];
        private readonly Lock                registryLock  = new ();

        #endregion

        #region Properties

        /// <summary>Where the index lies.</summary>
        public String  Directory  { get; }

        /// <summary>The index.</summary>
        public String  IndexPath
            => Path.Combine(Directory, IndexFileName);

        /// <summary>Every root, by its operator and then the newest first.</summary>
        public IReadOnlyList<OperatorRoot>  All
        {
            get
            {
                lock (registryLock)
                    return [.. roots.OrderBy(root => root.CPO, StringComparer.Ordinal).ThenByDescending(root => root.NotAfter)];
            }
        }

        #endregion

        #region Constructor(s)

        /// <summary>
        /// The registry in the given directory, read.
        /// </summary>
        /// <exception cref="InvalidOperationException">When the index is there but cannot be read.</exception>
        public OperatorRootRegistry(String Directory)
        {

            this.Directory = Directory;

            System.IO.Directory.CreateDirectory(Directory);

            if (!File.Exists(IndexPath))
                return;

            try
            {

                using var reader = new JsonTextReader(new StringReader(File.ReadAllText(IndexPath))) { DateParseHandling = DateParseHandling.None };

                foreach (var json in (JObject.Load(reader)["roots"] as JArray ?? []).Children<JObject>())
                {

                    if (!OperatorRoot.TryParse(json, out var root, out var error))
                        throw new InvalidOperationException(error);

                    roots.Add(root);

                }

            }
            catch (Exception e)
            {
                throw new InvalidOperationException($"The roots of the charge point operators '{IndexPath}' could not be read: {e.Message} Repair or remove the file and start again.", e);
            }

        }

        #endregion


        #region TryAdd(Root, out Added, out Error)

        /// <summary>
        /// A root written down - where the operator does not hold it already,
        /// which is no error: Added says which it was.
        /// </summary>
        public Boolean TryAdd(OperatorRoot                       Root,
                              out Boolean                        Added,
                              [NotNullWhen(false)] out String?   Error)
        {

            lock (registryLock)
            {

                if (roots.Any(root => root.CPO == Root.CPO && root.KeyId == Root.KeyId))
                {
                    Added = false;
                    Error = null;
                    return true;
                }

                roots.Add(Root);

                if (!TryWriteIndex(out Error))
                {
                    roots.Remove(Root);
                    Added = false;
                    return false;
                }

                Added = true;
                return true;

            }

        }

        #endregion

        #region TryRemove(CPO, KeyId, out Root, out Error)

        /// <summary>
        /// A root of an operator forgotten: false with no error where there
        /// is none of that kid, false with one where the index could not take
        /// it - and the root is still there.
        /// </summary>
        public Boolean TryRemove(String                             CPO,
                                 String                             KeyId,
                                 out OperatorRoot?                  Root,
                                 out String?                        Error)
        {

            lock (registryLock)
            {

                Root = roots.FirstOrDefault(root => String.Equals(root.CPO,   CPO,   StringComparison.OrdinalIgnoreCase) &&
                                                    String.Equals(root.KeyId, KeyId, StringComparison.OrdinalIgnoreCase));

                if (Root is null)
                {
                    Error = null;
                    return false;
                }

                var index = roots.IndexOf(Root);

                roots.RemoveAt(index);

                if (!TryWriteIndex(out Error))
                {
                    roots.Insert(index, Root);
                    return false;
                }

                return true;

            }

        }

        #endregion

        #region TryRemoveAllOf(CPO, out Removed, out Error)

        /// <summary>
        /// Every root of an operator forgotten, as the peering with it ends:
        /// false where the index could not take it - and the roots are still
        /// there.
        /// </summary>
        public Boolean TryRemoveAllOf(String                             CPO,
                                      out IReadOnlyList<OperatorRoot>    Removed,
                                      [NotNullWhen(false)] out String?   Error)
        {

            lock (registryLock)
            {

                var before  = roots.ToList();
                Removed     = [.. roots.Where(root => String.Equals(root.CPO, CPO, StringComparison.OrdinalIgnoreCase))];

                if (Removed.Count == 0)
                {
                    Error = null;
                    return true;
                }

                roots.RemoveAll(Removed.Contains);

                if (!TryWriteIndex(out Error))
                {
                    roots.Clear();
                    roots.AddRange(before);
                    Removed = [];
                    return false;
                }

                return true;

            }

        }

        #endregion


        private Boolean TryWriteIndex([NotNullWhen(false)] out String? Error)
        {

            var json       = new JObject(new JProperty("roots", new JArray(roots.Select(root => root.ToJSON()))));
            var temporary  = IndexPath + ".new";

            try
            {
                File.WriteAllText(temporary, json.ToString());
                File.Move        (temporary, IndexPath, overwrite: true);
            }
            catch (Exception e)
            {
                Error = $"The roots of the charge point operators '{IndexPath}' could not be written: {e.Message}";
                return false;
            }

            Error = null;
            return true;

        }

    }

}
