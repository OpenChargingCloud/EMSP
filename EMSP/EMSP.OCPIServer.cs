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

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.Hermod;

using cloud.charging.open.protocols.WWCP.NetworkingNode;
using cloud.charging.open.protocols.WWCP.Node.Logins;
using cloud.charging.open.protocols.WWCP.Node.Serving;
using cloud.charging.open.protocols.WWCP.Node.Connections;
using cloud.charging.open.protocols.WWCP.Node.Configuration;
using cloud.charging.open.protocols.OCPI.Transport;

using ConnectionType = cloud.charging.open.protocols.WWCP.Node.Connections.ConnectionType;

#endregion

namespace cloud.charging.open.EMSP
{

    /// <summary>
    /// The CPOs that connect to this EMSP to speak OCPI over a WebSocket or over
    /// SSH, rather than over HTTP, and the CPOs this EMSP connects to the same
    /// ways.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The node's message server of OCPI (<see cref="MessageServer"/> of
    /// WWCP_Node): a WebSocket server of a port of its own - 2359, beside the
    /// web interface at 2355 -, one per version of OCPI this EMSP speaks, and
    /// the SSH subsystem "ocpi@open.charging.cloud" of the node's SSH server.
    /// Switched off unless the "webSocketServer" section of the file says
    /// otherwise. The node starts it, stops it, and makes the connections
    /// this EMSP makes by itself, as it does for a roaming hub.
    /// </para>
    /// <para>
    /// <b>A CPO is written down twice</b>, as everybody who connects to a node
    /// is: as a connection of the type "CPO", of the version of OCPI it speaks
    /// - which lets it in, or which this EMSP makes -, and as a login, which
    /// says what it signs in with. Nothing that is not written down gets in.
    /// </para>
    /// <para>
    /// For now the line is held, and nothing goes over it: what OCPI says over
    /// it is what comes next.
    /// </para>
    /// </remarks>
    public partial class EMSP
    {

        #region Data

        /// <summary>
        /// The listener of the node's certificate store the WebSocket port of
        /// OCPI is: what it presents is a TLS server identity told "ocpi".
        /// </summary>
        public const String WebSocketListener = "ocpi";

        /// <summary>
        /// What a login of the WebSocket server of OCPI is.
        /// </summary>
        public const String CPONoun = "CPO";

        /// <summary>
        /// The TCP port a CPO connects to, unless the file says another: beside
        /// the web interface of this EMSP, and not on it.
        /// </summary>
        public static readonly IPPort DefaultWebSocketPort = IPPort.Parse(2359);

        /// <summary>
        /// What the door of the WebSocket port calls the port and who comes to it.
        /// </summary>
        public static readonly WebSocketSignInWords CPOWords = new () {
                                                                   Port            = "the WebSocket port of OCPI",
                                                                   Who             = "A CPO",
                                                                   PinnedLogin     = "the CPO",
                                                                   Realm           = "OCPI",
                                                                   Tags            = [ "ocpi", "cpo" ],
                                                                   InboundTags     = [ "ocpi", "cpo" ]
                                                               };

        private OCPINetworkingNode? ocpiNetworkingNode;

        #endregion

        #region Properties

        /// <summary>
        /// The networking node of OCPI of this EMSP: what a CPO connects to over
        /// a WebSocket or over SSH.
        /// </summary>
        public OCPINetworkingNode  OCPINetworkingNode
            => ocpiNetworkingNode ?? throw new InvalidOperationException("The networking node of OCPI of this EMSP is not built yet.");

        /// <summary>
        /// The WebSocket server of OCPI the CPOs connect to, and the SSH
        /// subsystem beside it: its settings, its logins, its accepted chains,
        /// and who is connected.
        /// </summary>
        public MessageServer       OCPIServer    { get; private set; } = default!;

        #endregion


        #region (private) BuildOCPIServer(Configuration)

        /// <summary>
        /// The connections of this EMSP - CPOs that connect, and CPOs it
        /// connects to, over OCPI only -, its networking node of OCPI, and the
        /// WebSocket server of OCPI; nothing listens yet - the node starts it.
        /// </summary>
        /// <param name="Configuration">The "webSocketServer" section of the file, where it says anything.</param>
        private void BuildOCPIServer(MessageServerConfiguration? Configuration)
        {

            #region The connections: CPOs, over OCPI only

            UseConnections(new ConnectionRules {
                               Types                  = [ ConnectionType.CPO ],
                               OCPP1_6                = false,
                               NamesTheNodeItLeadsTo  = false
                           },
                           $"emsp@{Environment.MachineName}",
                           "ocpi");

            #endregion

            #region The networking node of OCPI

            ocpiNetworkingNode = new OCPINetworkingNode(
                                     NetworkingNode_Id.Parse($"{PartyId.CountryCode}-{PartyId.PartyId}"),
                                     I18NString.Create($"The networking node of OCPI of the EMSP {PartyIdText}"),
                                     DNSClient,
                                     TimeProvider
                                 );

            #endregion

            #region The WebSocket server of OCPI, one per version this EMSP speaks

            OCPIServer = AddMessageServer(
                             new MessageServerProtocol(
                                 Name:                   "OCPI",
                                 Use:                    ConnectionUse.OCPI,
                                 Versions:               [.. OCPIVersions.Select (version => version.Label).
                                                                          Where  (OCPIWireNames.Versions.Contains)],
                                 SubprotocolsOf:         OCPIWireNames.SubprotocolsOf,
                                 Offer:                  connection => OCPIWireNames.Offer(connection.OCPIVersion ?? "", connection.Encoding),
                                 SshSubsystem:           OCPIWireNames.SshSubsystem,
                                 NetworkingNode:         () => OCPINetworkingNode,
                                 AttachWebSocketServer:  (version, settings) => OCPINetworkingNode.AttachWebSocketServer(
                                                                                    HTTPServiceName:             settings.HTTPServiceName,
                                                                                    IPAddress:                   settings.Address,
                                                                                    TCPPort:                     settings.TCPPort,
                                                                                    Description:                 settings.Description,
                                                                                    // The door decides: a CPO with a
                                                                                    // certificate has no password to send.
                                                                                    RequireAuthentication:       false,
                                                                                    SecWebSocketProtocols:       settings.SecWebSocketProtocols,
                                                                                    ClientCertificateValidator:  settings.ClientCertificateValidator,
                                                                                    ClientCertificateRequired:   settings.ClientCertificateRequired,
                                                                                    CheckCertificateRevocation:  settings.CheckCertificateRevocation
                                                                                ),
                                 AttachSshServer:        version => OCPINetworkingNode.AttachSshServer(version)
                             ),
                             new MessageServerSetup(
                                 Configuration:   Configuration,
                                 DefaultTCPPort:  DefaultWebSocketPort,
                                 Listener:        WebSocketListener,
                                 LoginNoun:       CPONoun,
                                 Words:           CPOWords,
                                 LogTags:         [ "ocpi", "cpo" ]
                             )
                         );

            #endregion

        }

        #endregion

    }

}
