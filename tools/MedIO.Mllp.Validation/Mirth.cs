using System.Net.Http.Headers;
using System.Text;
using MedIO.Mllp.Encodings;

namespace MedIO.Mllp.Validation;

/// <summary>Creates and deploys pass-through relay channels on a local Mirth Connect through its REST API.</summary>
internal sealed class Mirth : IDisposable
{
    private readonly HttpClient _http;

    public Mirth(string baseUrl, string user, string password)
    {
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator, // local, throwaway container
            CookieContainer = new System.Net.CookieContainer(),
        };
        _http = new HttpClient(handler) { BaseAddress = new Uri(baseUrl) };
        _http.DefaultRequestHeaders.Add("X-Requested-With", "OpenAPI");
        Login(user, password).GetAwaiter().GetResult();
    }

    public static string CharsetName(MessageEncoding e) => e switch
    {
        MessageEncoding.Utf8 => "UTF-8",
        MessageEncoding.Iso88591 => "ISO-8859-1",
        MessageEncoding.Windows1252 => "windows-1252",
        _ => "US-ASCII",
    };

    /// <summary>A channel that listens on MLLP, passes the bytes to a TCP sender, and returns the destination's reply as the ACK.</summary>
    public async Task DeployRelayAsync(string name, int listenPort, string targetHost, int targetPort, MessageEncoding encoding)
    {
        var id = Guid.NewGuid().ToString();
        var xml = ChannelXml(id, name, listenPort, targetHost, targetPort, CharsetName(encoding));
        using var create = await _http.PostAsync("/api/channels", new StringContent(xml, Encoding.UTF8, "application/xml"));
        await EnsureAsync(create, "create " + name);
        using var deploy = await _http.PostAsync($"/api/channels/{id}/_deploy?returnErrors=true", null);
        await EnsureAsync(deploy, "deploy " + name);
    }

    public async Task RemoveAllChannelsAsync()
    {
        var list = await _http.GetStringAsync("/api/channels");
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(list, """<channel version="[^"]+">\s*<id>([^<]+)</id>"""))
        {
            var id = m.Groups[1].Value;
            using var undeploy = await _http.PostAsync($"/api/channels/{id}/_undeploy?returnErrors=false", null);
            using var delete = await _http.DeleteAsync($"/api/channels/{id}");
        }
    }

    public void Dispose() => _http.Dispose();

    private async Task Login(string user, string password)
    {
        using var response = await _http.PostAsync("/api/users/_login", new FormUrlEncodedContent(new Dictionary<string, string> { ["username"] = user, ["password"] = password }));
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode || !body.Contains("SUCCESS", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Mirth login failed: " + body);
        }
    }

    private static async Task EnsureAsync(HttpResponseMessage response, string what)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Mirth {what} failed ({(int)response.StatusCode}): {await response.Content.ReadAsStringAsync()}");
        }
    }

    private const string Template = "${message.encodedData}";

    private static string Mode(string indent) =>
        $"""
        {indent}<transmissionModeProperties class="com.mirth.connect.plugins.mllpmode.MLLPModeProperties">
        {indent}  <pluginPointName>MLLP</pluginPointName>
        {indent}  <startOfMessageBytes>0B</startOfMessageBytes>
        {indent}  <endOfMessageBytes>1C0D</endOfMessageBytes>
        {indent}  <useMLLPv2>false</useMLLPv2>
        {indent}  <ackBytes>06</ackBytes>
        {indent}  <nackBytes>15</nackBytes>
        {indent}  <maxRetries>2</maxRetries>
        {indent}</transmissionModeProperties>
        """;

    private static string ChannelXml(string id, string name, int listenPort, string host, int port, string charset) =>
        $"""
        <channel version="4.5.2">
          <id>{id}</id>
          <nextMetaDataId>2</nextMetaDataId>
          <name>{name}</name>
          <description>Pass-through relay for MedIO interop</description>
          <revision>1</revision>
          <sourceConnector version="4.5.2">
            <metaDataId>0</metaDataId>
            <name>sourceConnector</name>
            <properties class="com.mirth.connect.connectors.tcp.TcpReceiverProperties" version="4.5.2">
              <pluginProperties/>
              <listenerConnectorProperties version="4.5.2">
                <host>0.0.0.0</host>
                <port>{listenPort}</port>
              </listenerConnectorProperties>
              <sourceConnectorProperties version="4.5.2">
                <responseVariable>d1</responseVariable>
                <respondAfterProcessing>true</respondAfterProcessing>
                <processBatch>false</processBatch>
                <firstResponse>false</firstResponse>
                <processingThreads>1</processingThreads>
                <resourceIds class="linked-hash-map"><entry><string>Default Resource</string><string>[Default Resource]</string></entry></resourceIds>
                <queueBufferSize>1000</queueBufferSize>
              </sourceConnectorProperties>
        {Mode("      ")}
              <serverMode>true</serverMode>
              <remoteAddress></remoteAddress>
              <remotePort></remotePort>
              <overrideLocalBinding>false</overrideLocalBinding>
              <reconnectInterval>5000</reconnectInterval>
              <receiveTimeout>0</receiveTimeout>
              <bufferSize>65536</bufferSize>
              <maxConnections>10</maxConnections>
              <keepConnectionOpen>true</keepConnectionOpen>
              <dataTypeBinary>false</dataTypeBinary>
              <charsetEncoding>{charset}</charsetEncoding>
              <respondOnNewConnection>0</respondOnNewConnection>
              <responseAddress></responseAddress>
              <responsePort></responsePort>
            </properties>
            <transformer version="4.5.2">
              <elements/>
              <inboundTemplate encoding="base64"></inboundTemplate>
              <outboundTemplate encoding="base64"></outboundTemplate>
              <inboundDataType>HL7V2</inboundDataType>
              <outboundDataType>HL7V2</outboundDataType>
              <inboundProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2DataTypeProperties" version="4.5.2"><serializationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2SerializationProperties" version="4.5.2"><handleRepetitions>true</handleRepetitions><handleSubcomponents>true</handleSubcomponents><useStrictParser>false</useStrictParser><useStrictValidation>false</useStrictValidation><stripNamespaces>false</stripNamespaces><segmentDelimiter>\r</segmentDelimiter><convertLineBreaks>true</convertLineBreaks></serializationProperties><deserializationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2DeserializationProperties" version="4.5.2"><useStrictParser>false</useStrictParser><useStrictValidation>false</useStrictValidation><segmentDelimiter>\r</segmentDelimiter></deserializationProperties><batchProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2BatchProperties" version="4.5.2"><splitType>MSH_Segment</splitType><batchScript></batchScript></batchProperties><responseGenerationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2ResponseGenerationProperties" version="4.5.2"><segmentDelimiter>\r</segmentDelimiter><successfulACKCode>AA</successfulACKCode><successfulACKMessage></successfulACKMessage><errorACKCode>AE</errorACKCode><errorACKMessage>An Error Occurred Processing Message.</errorACKMessage><rejectedACKCode>AR</rejectedACKCode><rejectedACKMessage>Message Rejected.</rejectedACKMessage><msh15ACKAccept>false</msh15ACKAccept><dateFormat>yyyyMMddHHmmss.SSS</dateFormat></responseGenerationProperties><responseValidationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2ResponseValidationProperties" version="4.5.2"><successfulACKCode>AA,CA</successfulACKCode><errorACKCode>AE,CE</errorACKCode><rejectedACKCode>AR,CR</rejectedACKCode><validateMessageControlId>true</validateMessageControlId><originalMessageControlId>Destination_Encoded</originalMessageControlId><originalIdMapVariable></originalIdMapVariable></responseValidationProperties></inboundProperties>
              <outboundProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2DataTypeProperties" version="4.5.2"><serializationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2SerializationProperties" version="4.5.2"><handleRepetitions>true</handleRepetitions><handleSubcomponents>true</handleSubcomponents><useStrictParser>false</useStrictParser><useStrictValidation>false</useStrictValidation><stripNamespaces>false</stripNamespaces><segmentDelimiter>\r</segmentDelimiter><convertLineBreaks>true</convertLineBreaks></serializationProperties><deserializationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2DeserializationProperties" version="4.5.2"><useStrictParser>false</useStrictParser><useStrictValidation>false</useStrictValidation><segmentDelimiter>\r</segmentDelimiter></deserializationProperties><batchProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2BatchProperties" version="4.5.2"><splitType>MSH_Segment</splitType><batchScript></batchScript></batchProperties><responseGenerationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2ResponseGenerationProperties" version="4.5.2"><segmentDelimiter>\r</segmentDelimiter><successfulACKCode>AA</successfulACKCode><successfulACKMessage></successfulACKMessage><errorACKCode>AE</errorACKCode><errorACKMessage>An Error Occurred Processing Message.</errorACKMessage><rejectedACKCode>AR</rejectedACKCode><rejectedACKMessage>Message Rejected.</rejectedACKMessage><msh15ACKAccept>false</msh15ACKAccept><dateFormat>yyyyMMddHHmmss.SSS</dateFormat></responseGenerationProperties><responseValidationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2ResponseValidationProperties" version="4.5.2"><successfulACKCode>AA,CA</successfulACKCode><errorACKCode>AE,CE</errorACKCode><rejectedACKCode>AR,CR</rejectedACKCode><validateMessageControlId>true</validateMessageControlId><originalMessageControlId>Destination_Encoded</originalMessageControlId><originalIdMapVariable></originalIdMapVariable></responseValidationProperties></outboundProperties>
            </transformer>
            <filter version="4.5.2">
              <elements/>
            </filter>
            <transportName>TCP Listener</transportName>
            <mode>SOURCE</mode>
            <enabled>true</enabled>
            <waitForPrevious>true</waitForPrevious>
          </sourceConnector>
          <destinationConnectors>
            <connector version="4.5.2">
              <metaDataId>1</metaDataId>
              <name>Destination 1</name>
              <properties class="com.mirth.connect.connectors.tcp.TcpDispatcherProperties" version="4.5.2">
                <pluginProperties/>
                <destinationConnectorProperties version="4.5.2">
                  <queueEnabled>false</queueEnabled>
                  <sendFirst>false</sendFirst>
                  <retryIntervalMillis>10000</retryIntervalMillis>
                  <regenerateTemplate>false</regenerateTemplate>
                  <retryCount>0</retryCount>
                  <rotate>false</rotate>
                  <includeFilterTransformer>false</includeFilterTransformer>
                  <threadCount>1</threadCount>
                  <threadAssignmentVariable></threadAssignmentVariable>
                  <validateResponse>false</validateResponse>
                  <resourceIds class="linked-hash-map"><entry><string>Default Resource</string><string>[Default Resource]</string></entry></resourceIds>
                  <queueBufferSize>1000</queueBufferSize>
                  <reattachAttachments>true</reattachAttachments>
                </destinationConnectorProperties>
        {Mode("        ")}
                <remoteAddress>{host}</remoteAddress>
                <remotePort>{port}</remotePort>
                <overrideLocalBinding>false</overrideLocalBinding>
                <localAddress>0.0.0.0</localAddress>
                <localPort>0</localPort>
                <sendTimeout>5000</sendTimeout>
                <bufferSize>65536</bufferSize>
                <maxConnections>1</maxConnections>
                <keepConnectionOpen>true</keepConnectionOpen>
                <checkRemoteHost>false</checkRemoteHost>
                <responseTimeout>5000</responseTimeout>
                <ignoreResponse>false</ignoreResponse>
                <queueOnResponseTimeout>false</queueOnResponseTimeout>
                <dataTypeBinary>false</dataTypeBinary>
                <charsetEncoding>{charset}</charsetEncoding>
                <template>{Template}</template>
              </properties>
              <transformer version="4.5.2">
                <elements/>
                <inboundTemplate encoding="base64"></inboundTemplate>
              <outboundTemplate encoding="base64"></outboundTemplate>
              <inboundDataType>HL7V2</inboundDataType>
                <outboundDataType>HL7V2</outboundDataType>
                <inboundProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2DataTypeProperties" version="4.5.2"><serializationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2SerializationProperties" version="4.5.2"><handleRepetitions>true</handleRepetitions><handleSubcomponents>true</handleSubcomponents><useStrictParser>false</useStrictParser><useStrictValidation>false</useStrictValidation><stripNamespaces>false</stripNamespaces><segmentDelimiter>\r</segmentDelimiter><convertLineBreaks>true</convertLineBreaks></serializationProperties><deserializationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2DeserializationProperties" version="4.5.2"><useStrictParser>false</useStrictParser><useStrictValidation>false</useStrictValidation><segmentDelimiter>\r</segmentDelimiter></deserializationProperties><batchProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2BatchProperties" version="4.5.2"><splitType>MSH_Segment</splitType><batchScript></batchScript></batchProperties><responseGenerationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2ResponseGenerationProperties" version="4.5.2"><segmentDelimiter>\r</segmentDelimiter><successfulACKCode>AA</successfulACKCode><successfulACKMessage></successfulACKMessage><errorACKCode>AE</errorACKCode><errorACKMessage>An Error Occurred Processing Message.</errorACKMessage><rejectedACKCode>AR</rejectedACKCode><rejectedACKMessage>Message Rejected.</rejectedACKMessage><msh15ACKAccept>false</msh15ACKAccept><dateFormat>yyyyMMddHHmmss.SSS</dateFormat></responseGenerationProperties><responseValidationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2ResponseValidationProperties" version="4.5.2"><successfulACKCode>AA,CA</successfulACKCode><errorACKCode>AE,CE</errorACKCode><rejectedACKCode>AR,CR</rejectedACKCode><validateMessageControlId>true</validateMessageControlId><originalMessageControlId>Destination_Encoded</originalMessageControlId><originalIdMapVariable></originalIdMapVariable></responseValidationProperties></inboundProperties>
                <outboundProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2DataTypeProperties" version="4.5.2"><serializationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2SerializationProperties" version="4.5.2"><handleRepetitions>true</handleRepetitions><handleSubcomponents>true</handleSubcomponents><useStrictParser>false</useStrictParser><useStrictValidation>false</useStrictValidation><stripNamespaces>false</stripNamespaces><segmentDelimiter>\r</segmentDelimiter><convertLineBreaks>true</convertLineBreaks></serializationProperties><deserializationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2DeserializationProperties" version="4.5.2"><useStrictParser>false</useStrictParser><useStrictValidation>false</useStrictValidation><segmentDelimiter>\r</segmentDelimiter></deserializationProperties><batchProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2BatchProperties" version="4.5.2"><splitType>MSH_Segment</splitType><batchScript></batchScript></batchProperties><responseGenerationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2ResponseGenerationProperties" version="4.5.2"><segmentDelimiter>\r</segmentDelimiter><successfulACKCode>AA</successfulACKCode><successfulACKMessage></successfulACKMessage><errorACKCode>AE</errorACKCode><errorACKMessage>An Error Occurred Processing Message.</errorACKMessage><rejectedACKCode>AR</rejectedACKCode><rejectedACKMessage>Message Rejected.</rejectedACKMessage><msh15ACKAccept>false</msh15ACKAccept><dateFormat>yyyyMMddHHmmss.SSS</dateFormat></responseGenerationProperties><responseValidationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2ResponseValidationProperties" version="4.5.2"><successfulACKCode>AA,CA</successfulACKCode><errorACKCode>AE,CE</errorACKCode><rejectedACKCode>AR,CR</rejectedACKCode><validateMessageControlId>true</validateMessageControlId><originalMessageControlId>Destination_Encoded</originalMessageControlId><originalIdMapVariable></originalIdMapVariable></responseValidationProperties></outboundProperties>
              </transformer>
              <responseTransformer version="4.5.2">
                <elements/>
                <inboundTemplate encoding="base64"></inboundTemplate>
              <outboundTemplate encoding="base64"></outboundTemplate>
              <inboundDataType>HL7V2</inboundDataType>
                <outboundDataType>HL7V2</outboundDataType>
                <inboundProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2DataTypeProperties" version="4.5.2"><serializationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2SerializationProperties" version="4.5.2"><handleRepetitions>true</handleRepetitions><handleSubcomponents>true</handleSubcomponents><useStrictParser>false</useStrictParser><useStrictValidation>false</useStrictValidation><stripNamespaces>false</stripNamespaces><segmentDelimiter>\r</segmentDelimiter><convertLineBreaks>true</convertLineBreaks></serializationProperties><deserializationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2DeserializationProperties" version="4.5.2"><useStrictParser>false</useStrictParser><useStrictValidation>false</useStrictValidation><segmentDelimiter>\r</segmentDelimiter></deserializationProperties><batchProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2BatchProperties" version="4.5.2"><splitType>MSH_Segment</splitType><batchScript></batchScript></batchProperties><responseGenerationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2ResponseGenerationProperties" version="4.5.2"><segmentDelimiter>\r</segmentDelimiter><successfulACKCode>AA</successfulACKCode><successfulACKMessage></successfulACKMessage><errorACKCode>AE</errorACKCode><errorACKMessage>An Error Occurred Processing Message.</errorACKMessage><rejectedACKCode>AR</rejectedACKCode><rejectedACKMessage>Message Rejected.</rejectedACKMessage><msh15ACKAccept>false</msh15ACKAccept><dateFormat>yyyyMMddHHmmss.SSS</dateFormat></responseGenerationProperties><responseValidationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2ResponseValidationProperties" version="4.5.2"><successfulACKCode>AA,CA</successfulACKCode><errorACKCode>AE,CE</errorACKCode><rejectedACKCode>AR,CR</rejectedACKCode><validateMessageControlId>true</validateMessageControlId><originalMessageControlId>Destination_Encoded</originalMessageControlId><originalIdMapVariable></originalIdMapVariable></responseValidationProperties></inboundProperties>
                <outboundProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2DataTypeProperties" version="4.5.2"><serializationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2SerializationProperties" version="4.5.2"><handleRepetitions>true</handleRepetitions><handleSubcomponents>true</handleSubcomponents><useStrictParser>false</useStrictParser><useStrictValidation>false</useStrictValidation><stripNamespaces>false</stripNamespaces><segmentDelimiter>\r</segmentDelimiter><convertLineBreaks>true</convertLineBreaks></serializationProperties><deserializationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2DeserializationProperties" version="4.5.2"><useStrictParser>false</useStrictParser><useStrictValidation>false</useStrictValidation><segmentDelimiter>\r</segmentDelimiter></deserializationProperties><batchProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2BatchProperties" version="4.5.2"><splitType>MSH_Segment</splitType><batchScript></batchScript></batchProperties><responseGenerationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2ResponseGenerationProperties" version="4.5.2"><segmentDelimiter>\r</segmentDelimiter><successfulACKCode>AA</successfulACKCode><successfulACKMessage></successfulACKMessage><errorACKCode>AE</errorACKCode><errorACKMessage>An Error Occurred Processing Message.</errorACKMessage><rejectedACKCode>AR</rejectedACKCode><rejectedACKMessage>Message Rejected.</rejectedACKMessage><msh15ACKAccept>false</msh15ACKAccept><dateFormat>yyyyMMddHHmmss.SSS</dateFormat></responseGenerationProperties><responseValidationProperties class="com.mirth.connect.plugins.datatypes.hl7v2.HL7v2ResponseValidationProperties" version="4.5.2"><successfulACKCode>AA,CA</successfulACKCode><errorACKCode>AE,CE</errorACKCode><rejectedACKCode>AR,CR</rejectedACKCode><validateMessageControlId>true</validateMessageControlId><originalMessageControlId>Destination_Encoded</originalMessageControlId><originalIdMapVariable></originalIdMapVariable></responseValidationProperties></outboundProperties>
              </responseTransformer>
              <filter version="4.5.2">
                <elements/>
              </filter>
              <transportName>TCP Sender</transportName>
              <mode>DESTINATION</mode>
              <enabled>true</enabled>
              <waitForPrevious>true</waitForPrevious>
            </connector>
          </destinationConnectors>
          <preprocessingScript>// Modify the message variable below to pre process data&#xd;
        return message;</preprocessingScript>
          <postprocessingScript>// This script executes once after a message has been processed&#xd;
        // Responses returned from here will be stored as "Postprocessor" in the response map&#xd;
        return;</postprocessingScript>
          <deployScript>// This script executes once when the channel is deployed&#xd;
        // You only have access to the globalMap and globalChannelMap here to persist data&#xd;
        return;</deployScript>
          <undeployScript>// This script executes once when the channel is undeployed&#xd;
        // You only have access to the globalMap and globalChannelMap here to persist data&#xd;
        return;</undeployScript>
          <properties version="4.5.2">
            <clearGlobalChannelMap>true</clearGlobalChannelMap>
            <messageStorageMode>DEVELOPMENT</messageStorageMode>
            <encryptData>false</encryptData>
            <encryptAttachments>false</encryptAttachments>
            <encryptCustomMetaData>false</encryptCustomMetaData>
            <removeContentOnCompletion>false</removeContentOnCompletion>
            <removeOnlyFilteredOnCompletion>false</removeOnlyFilteredOnCompletion>
            <removeAttachmentsOnCompletion>false</removeAttachmentsOnCompletion>
            <initialState>STARTED</initialState>
            <storeAttachments>false</storeAttachments>
            <metaDataColumns/>
            <attachmentProperties version="4.5.2">
              <type>None</type>
              <properties/>
            </attachmentProperties>
            <resourceIds class="linked-hash-map"><entry><string>Default Resource</string><string>[Default Resource]</string></entry></resourceIds>
          </properties>
        </channel>
        """;
}
