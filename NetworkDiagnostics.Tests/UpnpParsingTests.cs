using System.Net;
using System.Xml.Linq;
using NetworkDiagnostics.Core.Models;
using NetworkDiagnostics.Core.Services;

namespace NetworkDiagnostics.Tests;

public class UpnpParsingTests
{
    [Fact]
    public void Ssdp_location_header_is_found_case_insensitively()
    {
        const string response = "HTTP/1.1 200 OK\r\nCACHE-CONTROL: max-age=120\r\nLocation: http://192.168.1.1:5000/rootDesc.xml\r\nST: urn:schemas-upnp-org:device:InternetGatewayDevice:1\r\n\r\n";
        Assert.Equal("http://192.168.1.1:5000/rootDesc.xml", UpnpClient.ParseSsdpLocation(response));
    }

    [Fact]
    public void Ssdp_without_location() => Assert.Null(UpnpClient.ParseSsdpLocation("HTTP/1.1 200 OK\r\n\r\n"));

    private const string DeviceXml = """
        <?xml version="1.0"?>
        <root xmlns="urn:schemas-upnp-org:device-1-0">
          <device>
            <deviceType>urn:schemas-upnp-org:device:InternetGatewayDevice:1</deviceType>
            <friendlyName>Home Router</friendlyName>
            <deviceList><device>
              <deviceType>urn:schemas-upnp-org:device:WANDevice:1</deviceType>
              <deviceList><device>
                <deviceType>urn:schemas-upnp-org:device:WANConnectionDevice:1</deviceType>
                <serviceList>
                  <service>
                    <serviceType>urn:schemas-upnp-org:service:WANPPPConnection:1</serviceType>
                    <controlURL>/ctl/PPP</controlURL>
                  </service>
                  <service>
                    <serviceType>urn:schemas-upnp-org:service:WANIPConnection:1</serviceType>
                    <controlURL>/ctl/IPConn</controlURL>
                  </service>
                </serviceList>
              </device></deviceList>
            </device></deviceList>
          </device>
        </root>
        """;

    [Fact]
    public void Device_description_prefers_wanip_and_resolves_relative_control_url()
    {
        var gateway = UpnpClient.ParseDeviceDescription(DeviceXml, new Uri("http://192.168.1.1:5000/rootDesc.xml"));
        Assert.NotNull(gateway);
        Assert.Equal("Home Router", gateway!.FriendlyName);
        Assert.Equal("http://192.168.1.1:5000/ctl/IPConn", gateway.ControlUrl.ToString());
        Assert.Equal("urn:schemas-upnp-org:service:WANIPConnection:1", gateway.ServiceType);
    }

    [Fact]
    public void Device_description_honors_url_base()
    {
        string xml = DeviceXml.Replace("<root xmlns=\"urn:schemas-upnp-org:device-1-0\">", "<root xmlns=\"urn:schemas-upnp-org:device-1-0\"><URLBase>http://10.0.0.1:49152/</URLBase>");
        var gateway = UpnpClient.ParseDeviceDescription(xml, new Uri("http://192.168.1.1:5000/rootDesc.xml"));
        Assert.Equal("http://10.0.0.1:49152/ctl/IPConn", gateway!.ControlUrl.ToString());
    }

    [Fact]
    public void Device_without_wan_service_is_not_a_gateway() =>
        Assert.Null(UpnpClient.ParseDeviceDescription("<root><device><friendlyName>TV</friendlyName></device></root>", new Uri("http://192.168.1.5/")));

    [Fact]
    public void Soap_fault_is_parsed()
    {
        var doc = XDocument.Parse("""
            <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Body><s:Fault>
              <faultcode>s:Client</faultcode><faultstring>UPnPError</faultstring>
              <detail><UPnPError xmlns="urn:schemas-upnp-org:control-1-0"><errorCode>718</errorCode><errorDescription>ConflictInMappingEntry</errorDescription></UPnPError></detail>
            </s:Fault></s:Body></s:Envelope>
            """);
        Assert.Equal((718, "ConflictInMappingEntry"), UpnpClient.ParseFault(doc));
    }

    [Fact]
    public void Successful_response_has_no_fault() =>
        Assert.Null(UpnpClient.ParseFault(XDocument.Parse("<Envelope><Body><GetExternalIPAddressResponse><NewExternalIPAddress>203.0.113.9</NewExternalIPAddress></GetExternalIPAddressResponse></Body></Envelope>")));

    [Fact]
    public void Mapping_entry_is_parsed()
    {
        var doc = XDocument.Parse("""
            <s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Body>
            <u:GetGenericPortMappingEntryResponse xmlns:u="urn:schemas-upnp-org:service:WANIPConnection:1">
              <NewRemoteHost></NewRemoteHost><NewExternalPort>7777</NewExternalPort><NewProtocol>UDP</NewProtocol>
              <NewInternalPort>7777</NewInternalPort><NewInternalClient>192.168.1.50</NewInternalClient><NewEnabled>1</NewEnabled>
              <NewPortMappingDescription>Network Diagnostics - Game</NewPortMappingDescription><NewLeaseDuration>0</NewLeaseDuration>
            </u:GetGenericPortMappingEntryResponse></s:Body></s:Envelope>
            """);
        var mapping = UpnpClient.ParseMapping(doc);
        Assert.Equal(new UpnpMapping(7777, PortProtocol.Udp, IPAddress.Parse("192.168.1.50"), 7777, true, "Network Diagnostics - Game", 0), mapping);
    }

    [Fact]
    public void Soap_envelope_escapes_argument_values()
    {
        string xml = UpnpClient.BuildSoapEnvelope("urn:schemas-upnp-org:service:WANIPConnection:1", "AddPortMapping",
            [("NewPortMappingDescription", "Tom & Jerry <server>")]);
        var doc = XDocument.Parse(xml); // must be well-formed
        Assert.Equal("Tom & Jerry <server>", doc.Descendants().Single(e => e.Name.LocalName == "NewPortMappingDescription").Value);
        Assert.Contains("<u:AddPortMapping xmlns:u=\"urn:schemas-upnp-org:service:WANIPConnection:1\">", xml);
    }
}
