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

using org.GraphDefined.Vanaheimr.Illias;
using org.GraphDefined.Vanaheimr.Hermod;

using cloud.charging.open.protocols.WWCP.NetworkingNode;
using cloud.charging.open.protocols.WWCP.Node.Logins;
using cloud.charging.open.protocols.WWCP.Node.Serving;
using cloud.charging.open.protocols.WWCP.Node.Connections;
using cloud.charging.open.protocols.WWCP.Node.Configuration;
using cloud.charging.open.protocols.OCPI.Node;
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
        /// The switch that puts the WebSocket port of OCPI into the .socket unit
        /// --systemd-socket writes. Not by default: the WebSocket server is
        /// switched off where the file says nothing, and a socket no listener
        /// takes is a warning in the journal at every start.
        /// </summary>
        public const String OCPISocketSwitch = "--ocpi-socket";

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

        /// <summary>
        /// The rights profiles of a CPO this EMSP brings, beside "full": the
        /// node's from its first start, to change or to remove.
        /// </summary>
        public static readonly IReadOnlyList<RightsProfile> CPOPresets = [

            new ("readOnly",
                 "Read only",
                 ConnectionUse.OCPI,
                 [ "*:read" ],
                 [ "*" ],
                 I18NString.Create("A CPO that may read what the EMSP knows, and change nothing; it is told everything."))

        ];

        /// <summary>
        /// The rights profiles of a CPO as a peer of this EMSP - one it
        /// connects to, or one let in as an inbound connection - this EMSP
        /// brings: the presets of the two roles a CPO has here, Observer and
        /// Service, both with every right, as before the rights of peers were
        /// held to anything; and "readOnly", for a peer given it by its name.
        /// Written into peers.json once, and the node's from then on, to
        /// narrow or to remove; the rights of a peer are read with the
        /// catalogue of OCPI, as those of a login.
        /// </summary>
        public static readonly IReadOnlyList<RightsProfile> CPOPeerPresets = [

            new ("peer.observer",
                 "Observer",
                 ConnectionUse.OCPI,
                 [ "*" ],
                 [ "*" ],
                 I18NString.Create("A CPO the EMSP keeps connected: it may ask everything, and is told everything, until its rights say less.")),

            new ("peer.service",
                 "Service",
                 ConnectionUse.OCPI,
                 [ "*" ],
                 [ "*" ],
                 I18NString.Create("A CPO the EMSP connects to when it is needed: it may ask everything, and is told everything, until its rights say less.")),

            .. CPOPresets

        ];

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


        #region (static) SystemdListensOf(Rest)

        /// <summary>
        /// The sockets of the EMSP's own switches as lines of the .socket unit
        /// --systemd-socket writes: with --ocpi-socket the WebSocket port of
        /// OCPI, on every address, as the WebSocket server listens where the
        /// file names no address; nothing otherwise. A port the file names
        /// instead of 2359 is not known here, and is a line of its own.
        /// </summary>
        /// <param name="Rest">The switches of the command line that are not every node's.</param>
        public static IEnumerable<String> SystemdListensOf(IEnumerable<String> Rest)

            => Rest.Contains(OCPISocketSwitch)
                   ? [ $"ListenStream={DefaultWebSocketPort}" ]
                   : [];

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

            // A connection this EMSP makes names the CPO it leads to - its party
            // in OCPI, "DE-GEF" -, as the server of the CPO does not say it.
            UseConnections(new ConnectionRules {
                               Types                = [ ConnectionType.CPO ],
                               NamesWhoIsThereOver  = new HashSet<ConnectionUse> { ConnectionUse.OCPI }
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

            // What a CPO may ask over its line, and is told, is what the
            // rights profiles of its login and of its group say - "full" where
            // they say nothing.
            ocpiNetworkingNode.Messaging.RequestGate = (line, action, payload) => WhyMayNotHandle(line.Connection, ConnectionUse.OCPI, action, payload, MessageDirection.In);
            ocpiNetworkingNode.Messaging.SendGate    = (line, action, payload) => WhyMayNotHandle(line.Connection, ConnectionUse.OCPI, action, payload, MessageDirection.Out);

            // Who asks is the CPO whose connection the line is, where that names a
            // party. A connection this EMSP makes may name none: it is of its one
            // partner, where it has just one. Otherwise nothing is read or changed
            // over it, and only a card may be asked about at the moment it is used.
            ocpiNetworkingNode.Messaging.PartyOf        = CPOOf;
            ocpiNetworkingNode.Messaging.AnswerNoParty  = true;

            // What a CPO asks over its line - a token, at the moment it is
            // used -, answered by the version the line speaks.
            foreach (var version in OCPIVersions)
                version.AnswerOverTheLine(ocpiNetworkingNode.Messaging);

            #endregion

            #region The WebSocket server of OCPI, one per version this EMSP speaks

            OCPIServer = AddMessageServer(
                             OCPIMessageServer.Protocol(
                                 NetworkingNode:  () => OCPINetworkingNode,
                                 Versions:        OCPIVersions.Select(version => version.Label),
                                 Presets:         CPOPresets,
                                 PeerPresets:     CPOPeerPresets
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

        #region CPOOf(Line)

        /// <summary>
        /// The party at the far end of a line of OCPI: that of the connection of
        /// the CPO it is - one that comes in, by the name the CPO came under, one
        /// this EMSP makes, by the name it gave the far end -, of the version the
        /// line speaks. One this EMSP makes that names no party is of the only
        /// partner, where there is just one; or else null.
        /// </summary>
        /// <param name="Line">A line of OCPI.</param>
        public OCPIParty? CPOOf(OCPIMessageLine Line)

            => Connections?.Connections.FirstOrDefault(connection => connection.OCPIVersion is not null &&
                                                                     connection.OCPIVersion == Line.Version &&
                                                                     (connection.Inbound
                                                                          ? connection.InboundName == Line.FarEnd.ToString() || NextHopOf(connection) == Line.FarEnd
                                                                          : NextHopOf(connection) == Line.FarEnd)) is { } connection

                   ? OCPIPartnerLines.PartyOf(connection) ??
                         (connection.Inbound
                              ? null
                              : OCPIVersions.FirstOrDefault(version => version.Label == connection.OCPIVersion)?.TheOnlyCPO)
                   : null;

        #endregion

    }

}
