using SomeIP.Core;
using System.IO.Compression;
using System.Xml.Linq;
using System.Text.Json;

public class WorkbookTests
{
    static string Sample=>Path.Combine(AppContext.BaseDirectory,"Communication.xlsx");
    static string Periodic=>Path.Combine(AppContext.BaseDirectory,"Periodic.xlsx");

    [Fact]
    public void PeriodicSample()
    {
        var basic=Station.Load(Sample).Single();
        Assert.Null(basic.Cyclic);
        Assert.Null(basic.Discovery);
        var s=Station.Load(Periodic).Single();
        var cycle=Assert.Single(s.Cyclic!);
        Assert.Equal(500,cycle.IntervalMs);
        var op=s.Outbound.Single(o=>o.Name==cycle.Operation);
        var bytes=cycle.Payload(op);
        Assert.Equal(0,cycle.Counter!.Write(bytes,15));
        Assert.Equal("AF2A",Convert.ToHexString(bytes));
        var groups=s.Discovery!.Groups(s);
        Assert.Equal(2,groups.Count);
        Assert.Equal("8001",groups[1].Single().MethodId);
        Assert.Equal(0.01m,groups[2].Single().RequestFields!.Single().Scale);
        Assert.DoesNotContain(s.Outbound,o=>o.Type==Kind.Notification);
    }

    [Fact]
    public void LoadSample()
    {
        var s=Assert.Single(Station.Load(Sample));
        Assert.True(s.Simulation && s.ClientOnly);
        Assert.Equal(0x101,s.PC.Client);
        Assert.Equal(4,s.Outbound.Length);
        var voltage=s.Outbound[0];
        Assert.Equal("0010",voltage.MethodId);
        Assert.Equal(12.50m,PayloadCodec.Decode(voltage.ResponseFields,voltage.Service.Value).Values!["voltage"]);
        var target=s.Outbound.Single(x=>x.Name=="SetTarget");
        var bytes=PayloadCodec.Encode(target.RequestFields!,JsonSerializer.SerializeToElement(new {target=20.5,enabled=true}));
        Assert.Equal("CD0001",Convert.ToHexString(bytes));
        Assert.Equal(Kind.NoReturn,s.Outbound.Last().Type);
    }

    [Theory]
    [InlineData("D5","0x8000","str")]
    [InlineData("D5","10","n")]
    [InlineData("H5","0F","str")]
    [InlineData("G6","F","str")]
    [InlineData("A6","Other","str")]
    [InlineData("B6","ReadVoltage","str")]
    [InlineData("B4","操作","str")]
    [InlineData("H5","04E2","f")]
    public void InvalidCell(string address,string value,string type)
        => CheckCell(Sample,2,"通信操作",address,value,type);

    [Theory]
    [InlineData(4,"C5","9","n")]
    [InlineData(4,"B5","Missing","str")]
    [InlineData(4,"D5","2","n")]
    [InlineData(4,"D5","0.5","n")]
    [InlineData(5,"C5","0012","str")]
    [InlineData(5,"D5","0000","str")]
    [InlineData(5,"E6","0002","str")]
    [InlineData(5,"F5","FF","str")]
    [InlineData(5,"G5","Missing","str")]
    [InlineData(5,"A5","Missing","str")]
    [InlineData(5,"K6","0x5002","str")]
    [InlineData(5,"L6","2","n")]
    [InlineData(5,"K5","5001","n")]
    [InlineData(5,"L6","","str")]
    public void InvalidAutomation(int sheet,string address,string value,string type)
        => CheckCell(Periodic,sheet,sheet==4?"周期送信":"通知購読",address,value,type);

    static void CheckCell(string source,int number,string name,string address,string value,string type)
    {
        var ex=Assert.Throws<FormatException>(()=>Modified(source,number,sheet=>
        {
            var cell=sheet.Descendants().Single(c=>(string?)c.Attribute("r")==address);
            XNamespace x=cell.Name.Namespace;
            cell.SetAttributeValue("t",type);
            cell.SetElementValue(x+"v",value);
            if(type=="f") cell.SetElementValue(x+"f","1+1");
        }));
        Assert.Contains(name+"!"+address,ex.Message);
    }

    [Fact]
    public void NotifyOnlyHasIndependentTypes()
    {
        var s=Station.Load(Path.Combine(AppContext.BaseDirectory,"ListenOnly.xlsx")).Single();
        Assert.Empty(s.Outbound);
        Assert.All(s.ECU.Operations,x=>Assert.Equal(Kind.Notification,x.Type));
        Assert.Equal("temperature",s.Discovery!.Event(s).RequestFields!.Single().Name);
    }

    [Fact]
    public void PhysicalOrderDoesNotChangePayloadLayout()
    {
        var station=Modified(Sample,3,sheet=>{
            foreach(var col in "ABCDEFGHIJK")
            {
                var first=sheet.Descendants().Single(x=>(string?)x.Attribute("r")==col+"7");
                var last=sheet.Descendants().Single(x=>(string?)x.Attribute("r")==col+"8");
                var copy=new XElement(first);
                first.ReplaceWith(new XElement(last));
                last.ReplaceWith(copy);
            }
            var row7=sheet.Descendants().Single(x=>x.Name.LocalName=="row" && (string?)x.Attribute("r")=="7");
            var row8=sheet.Descendants().Single(x=>x.Name.LocalName=="row" && (string?)x.Attribute("r")=="8");
            foreach(var c in row7.Elements()) c.SetAttributeValue("r",c.Attribute("r")!.Value[..1]+"7");
            foreach(var c in row8.Elements()) c.SetAttributeValue("r",c.Attribute("r")!.Value[..1]+"8");
        });
        Assert.Equal(new[]{"target","enabled"},station.Outbound.Single(x=>x.Name=="SetTarget").RequestFields!.Select(x=>x.Name));
    }

    [Fact]
    public void RejectDuplicateOrder()=>CheckCell(Sample,3,"データ項目","K8","1","n");

    [Fact]
    public void NoReturnOnlyDoesNotAddImplicitRequest()
    {
        var s=Modified(Sample,2,sheet=>{
            foreach(var cell in sheet.Descendants().Where(x=>(string?)x.Attribute("r") is "F5" or "F6" or "F7"))
                cell.Element(cell.Name.Namespace+"v")!.Value="NoReturn";
            foreach(var cell in sheet.Descendants().Where(x=>(string?)x.Attribute("r") is "H5" or "H6" or "H7")) cell.RemoveNodes();
        },removeFields:true);
        Assert.Equal(4,s.Outbound.Length);
        Assert.All(s.Outbound,x=>Assert.Equal(Kind.NoReturn,x.Type));
    }

    [Fact]
    public async Task DiscoveryCanUseDifferentServiceThanFirstRequest()
    {
        var s=Modified(Periodic,2,sheet=>{
            var cell=sheet.Descendants().Single(x=>(string?)x.Attribute("r")=="C5");
            cell.Element(cell.Name.Namespace+"v")!.Value="0x6001";
        });
        Assert.Equal("6001",s.ECU.ServiceId);
        Assert.Equal("5001",s.Discovery!.Event(s).ServiceId);
        // The SD protocol tests use the default ports concurrently.
        s=s with { Discovery=s.Discovery with {Port=31448,SimulationPort=31449} };
        await using var link=await Connection.OpenAsync(s,_=>{},default);
        await using var sub=new Subscription(s,link,_=>{});
        using var timeout=new CancellationTokenSource(4500);
        while(sub.Count<2 && !sub.Finished) await Task.Delay(30,timeout.Token);
        Assert.True(sub.Count>=2,sub.Status);
        Assert.Equal(0x5001,sub.LastNotification!.Service);
        Assert.Contains(sub.CurrentOffers,x=>x.Matches(s));
    }

    static Station Modified(string source,int number,Action<XDocument> change,bool removeFields=false)
    {
        string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".xlsx");
        File.Copy(source,path);
        try
        {
            using(var zip=ZipFile.Open(path,ZipArchiveMode.Update))
            {
                string part=$"xl/worksheets/sheet{number}.xml";
                var entry=zip.GetEntry(part)!;
                XDocument sheet;
                using(var stream=entry.Open()) sheet=XDocument.Load(stream);
                change(sheet);
                entry.Delete();
                if(removeFields)
                {
                    var data=zip.GetEntry("xl/worksheets/sheet3.xml")!;
                    XDocument doc;
                    using(var input=data.Open()) doc=XDocument.Load(input);
                    doc.Descendants().Where(x=>x.Name.LocalName=="row" && (int)x.Attribute("r")!>4).Remove();
                    data.Delete();
                    using var output=zip.CreateEntry("xl/worksheets/sheet3.xml").Open();
                    doc.Save(output);
                }
                using var dest=zip.CreateEntry(part).Open();
                sheet.Save(dest);
            }
            return Station.Load(path).Single();
        }
        finally { File.Delete(path); }
    }
}
