using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace SomeIP.Core;

// Read the three base tables and optional automation tables without starting Excel.
internal static class StationWorkbook
{
    static readonly XNamespace X = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    sealed record Row(string Sheet, int Number, string[] Data)
    {
        public string At(int i) => $"{Sheet}!{(char)('A'+i)}{Number}";
        public FormatException Bad(int i,string message) => new($"{At(i)}   {message}");
        public string Get(int i) => Data[i].Length>0 ? Data[i] : throw Bad(i,"必須項目です。");
        public string Pick(int i,params string[] options) => options.Contains(Get(i)) ? Data[i] :
            throw Bad(i,string.Join(" / ",options)+" から選んでください。");
        public int Optional(int i,int min,int max,int fallback) => Data[i]=="" ? fallback : Int(i,min,max);
        public int Int(int i,int min,int max) => int.TryParse(Get(i),NumberStyles.None,Inv,out int n) && n>=min && n<=max
            ? n : throw Bad(i,$"{min}～{max} の整数を入力してください。");
        public decimal Real(int i,decimal fallback) => Data[i]=="" ? fallback :
            decimal.TryParse(Data[i],NumberStyles.Float,Inv,out var n) ? n : throw Bad(i,"数値を入力してください。");
        static string Strip(string s) => s.StartsWith("0x",StringComparison.OrdinalIgnoreCase) ? s[2..] : s;
        public string Id(int i,ushort max=65535)
        {
            string hex=Strip(Get(i));
            if(hex.Length!=4 || !ushort.TryParse(hex,NumberStyles.AllowHexSpecifier,Inv,out ushort id) || id>max)
                throw Bad(i,$"16 進 4 桁で 0000～{max:X4} を指定してください。");
            return hex.ToUpperInvariant();
        }
        public string Body(int i)
        {
            if(Data[i]=="") return "";
            try
            {
                byte[] bytes=Operation.Hex(Strip(Data[i]));
                if(bytes.Length==0) throw new FormatException();
                return Convert.ToHexString(bytes);
            }
            catch(FormatException){throw Bad(i,"HEX は 2 桁ずつ入力してください。例 04 E2");}
        }
    }

    static Cycle[] ReadCycles(Row[] rows,List<Operation> actions)
    {
        List<Cycle> result=[];
        foreach(var r in rows)
        {
            string name=r.Get(1);
            var op=actions.SingleOrDefault(o=>o.Name==name) ?? throw r.Bad(1,"通信操作にない操作名です。");
            if(result.Any(c=>c.Operation==name)) throw r.Bad(1,"同じ操作の周期指定が重複しています。");
            CycleCounter? counter=null;
            if(r.Data.Skip(3).Any(v=>v!=""))
            {
                counter=new CycleCounter(r.Int(3,0,65534),r.Optional(4,0,7,0),r.Optional(5,1,8,4),
                    r.Optional(6,0,255,0),r.Data[7]=="" ? null : r.Int(7,0,255));
                try { counter.Validate(Operation.Hex(op.RequestHex).Length); }
                catch(FormatException) {throw r.Bad(3,"カウンタの位置・幅・初期値・最大値と要求の長さを確認してください。");}
            }
            result.Add(new Cycle(name,r.Int(2,10,3600000),Counter:counter));
        }
        return result.ToArray();
    }

    static (string Service,byte Version) SubscriptionTarget(Row[] rows,List<Operation> actions)
    {
        if(rows[0].Data.Length==10)
        {
            var candidates=actions.Select(a=>(a.ServiceId,a.Version)).Distinct().ToArray();
            if(candidates.Length==1) return candidates[0];
            throw rows[0].Bad(10,"購読先を特定できません。K4 に Service ID、L4 に版を追加し、この台の購読先を指定してください。");
        }
        (string Service,byte Version)? target=null;
        foreach(var r in rows)
        {
            if(r.Data[10]=="" && r.Data[11]=="") continue;
            var item=(r.Id(10,65534),(byte)r.Int(11,0,255));
            if(target!=null && target.Value!=item)
                throw r.Bad(target.Value.Service!=item.Item1 ? 10 : 11,"同じ台の通知には同じ Service ID と版を指定してください。");
            target=item;
        }
        return target ?? throw rows[0].Bad(10,"この台の Service ID と版を同じ行に指定してください。");
    }

    static Discovery? ReadEvents(Row[] rows,List<Operation> actions,bool mock,string transport,
        Dictionary<(string,string,string),List<Field>> sets)
    {
        if(rows.Length==0) return null;
        if(transport!="UDP") throw rows[0].Bad(0,"通知購読の通信方式は UDP を指定してください。");
        var target=SubscriptionTarget(rows,actions);
        Dictionary<string,List<string>> groups=[];
        string? instance=null, multicast=null;
        int? port=null, simulationPort=null;
        foreach(var r in rows)
        {
            string eventName=r.Get(1), id=r.Id(2), group=r.Id(3), inst=r.Id(4,65534);
            if(Convert.ToUInt16(id,16)<0x8000) throw r.Bad(2,"イベント ID は 8000～FFFF です。");
            if(group=="0000") throw r.Bad(3,"グループ ID は 0001～FFFF です。");
            if(inst=="0000" || instance!=null && instance!=inst) throw r.Bad(4,"台内のインスタンスを 0001～FFFE の同じ値にしてください。");
            instance=inst;
            if(actions.Any(o=>o.Name==eventName)) throw r.Bad(1,"操作名または通知名が重複しています。");
            if(actions.Any(o=>o.MethodId==id)) throw r.Bad(2,"イベント ID が重複しています。");
            Field[]? fields=sets.GetValueOrDefault((r.Get(0),eventName,"通知"))?.ToArray();
            if(fields!=null && r.Data[6]!="")
                throw r.Bad(6,"「データ項目」に通知の定義があります。応答形式参照との併用はできません。");
            if(r.Data[6]!="")
                fields=actions.FirstOrDefault(o=>o.Name==r.Data[6] && o.Type==Kind.Request)?.ResponseFields
                    ?? throw r.Bad(6,"応答項目がある操作名を指定するか、空欄にしてください。");
            string hex=r.Body(5);
            if(!mock && hex!="") throw r.Bad(5,"模擬以外では模擬通知を消してください。");
            if(mock && PayloadCodec.Decode(fields,Operation.Hex(hex)).Error!=null) throw r.Bad(5,"通知と参照した応答形式が一致しません。");
            if(r.Data[7]!="")
            {
                if(mock || !System.Net.IPAddress.TryParse(r.Data[7],out var address) || address.GetAddressBytes().Length!=4 ||
                    address.GetAddressBytes()[0] is <224 or >239 || multicast!=null && multicast!=r.Data[7])
                    throw r.Bad(7,"模擬では空欄、それ以外は台内で共通の SD マルチキャスト IPv4 を指定してください。");
                multicast=r.Data[7];
            }
            int? Port(int i,int? previous)
            {
                if(r.Data[i]=="") return previous;
                int number=r.Int(i,1,65535);
                if(previous!=null && previous!=number) throw r.Bad(i,"台内で異なるポートは指定できません。");
                return number;
            }
            port=Port(8,port);
            simulationPort=Port(9,simulationPort);
            if(!mock && simulationPort!=null) throw r.Bad(9,"模擬以外では模擬 SD ポートを消してください。");
            actions.Add(new Operation(eventName,target.Service,id,target.Version,Type:Kind.Notification,
                RequestHex:hex,RequestFields:fields));
            if(!groups.TryGetValue(group,out var ids)) groups[group]=ids=[];
            ids.Add(id);
        }
        if(!mock && multicast==null) throw rows[0].Bad(7,"SD マルチキャスト IPv4 が必要です。");
        var primary=groups.First();
        return new Discovery(instance!,primary.Key,primary.Value[0],Port:port??30490,SimulationPort:simulationPort??30491,
            Multicast:multicast, AdditionalEventIds:primary.Value.Skip(1).ToArray(),
            AdditionalGroups:groups.Skip(1).Select(g=>new EventGroupConfig(g.Key,g.Value.ToArray())).ToArray())
            { WorkbookService=(Convert.ToUInt16(target.Service,16),target.Version) };
    }

    static XDocument Read(ZipArchive file,string path)
    {
        var part=file.GetEntry(path) ?? throw new FormatException($"Excel の {path} が見つかりません。");
        if(part.Length>16*1024*1024) throw new FormatException($"{path} のサイズが大きすぎます。");
        using var stream=part.Open();
        using var xml=XmlReader.Create(stream,new XmlReaderSettings{ DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null,MaxCharactersInDocument=16*1024*1024 });
        return XDocument.Load(xml);
    }

    static string Rich(XElement cell) => string.Concat(cell.Descendants(X+"t").Where(t=>t.Parent?.Name!=X+"rPh").Select(t=>t.Value));

    public static Station[] Load(string path)
    {
        using var zip=ZipFile.OpenRead(path);
        var sheets=Read(zip,"xl/workbook.xml").Descendants(X+"sheet").ToArray();
        var links=Read(zip,"xl/_rels/workbook.xml.rels").Root!.Elements().ToDictionary(e=>(string)e.Attribute("Id")!);
        var strings=zip.GetEntry("xl/sharedStrings.xml")==null ? [] : Read(zip,"xl/sharedStrings.xml").Descendants(X+"si").Select(Rich).ToArray();
        Row[] Table(string name,string columns,params int[] hexColumns)
        {
            var headers=columns.Split('|');
            int legacyWidth=name switch { "通知購読" or "データ項目"=>10, _=>headers.Length };
            var sheet=sheets.SingleOrDefault(s=>(string?)s.Attribute("name")==name);
            if(sheet?.Attribute(R+"id")?.Value is not string id || !links.TryGetValue(id,out var rel) ||
                rel.Attribute("TargetMode")?.Value=="External") throw new FormatException($"シート「{name}」を確認してください。");
            var target=(string)rel.Attribute("Target")!;
            var rows=Read(zip,target.StartsWith('/') ? target[1..] : "xl/"+target).Descendants(X+"row");
            List<Row> data=[];
            bool header=false;
            foreach(var item in rows)
            {
                int n=(int)item.Attribute("r")!;
                if(n<4) continue;
                var row=new Row(name,n,new string[headers.Length]);
                Array.Fill(row.Data,"");
                foreach(var c in item.Elements(X+"c"))
                {
                    string addr=(string)c.Attribute("r")!;
                    int i=addr[0]-'A';
                    if(c.Element(X+"f")!=null) throw new FormatException($"{name}!{addr}   数式は使わず、値を貼り付けてください。");
                    var type=(string?)c.Attribute("t") ?? "n";
                    string val=type=="inlineStr" ? Rich(c) : c.Element(X+"v")?.Value ?? "";
                    if(val=="") continue;
                    if(type=="s") val=strings[int.Parse(val,Inv)];
                    if(i<0 || i>=headers.Length || addr[1..]!=n.ToString(Inv))
                        throw new FormatException($"{name}!{addr}   見出しの範囲外です。");
                    if(type is not ("s" or "str" or "inlineStr" or "n")) throw row.Bad(i,"文字または数値で入力してください。");
                    if(n>4 && type=="n" && hexColumns.Contains(i)) throw row.Bad(i,"HEX は文字列で入力してください。例 0x0010");
                    row.Data[i]=val.Trim();
                }
                if(n==4)
                {
                    if(row.Data.Skip(legacyWidth).All(string.IsNullOrEmpty)) headers=headers[..legacyWidth];
                    for(int i=0;i<headers.Length;i++) if(row.Data[i]!=headers[i]) throw row.Bad(i,$"見出しは「{headers[i]}」です。");
                    header=true;
                }
                else if(row.Data.Any(v=>v.Length>0)) data.Add(row);
            }
            if(!header) throw new FormatException($"{name}!A4   見出しがありません。");
            return data.ToArray();
        }

        var targets=Table("接続先","台名|モード|通信方式|PC IPv4|PCポート|ECU IPv4|ECUポート|Client ID|待ち時間ms",7);
        var ops=Table("通信操作","台名|操作名|Service ID|Method ID|版|種別|要求HEX|模擬応答HEX|メモ",2,3,6,7);
        var fields=Table("データ項目","台名|操作名|方向|項目名|型|バイト順|倍率|加算値|単位|長さ|並び順");
        bool Has(string name)=>sheets.Any(s=>(string?)s.Attribute("name")==name);
        Row[] cycles=Has("周期送信") ? Table("周期送信","台名|操作名|周期ms|バイト位置|ビット位置|幅bit|初期値|最大値") : [];
        Row[] events=Has("通知購読") ? Table("通知購読","台名|通知名|Event ID|Group ID|Instance ID|模擬通知HEX|応答形式参照|SDマルチキャスト|SDポート|模擬SDポート|Service ID|版",2,3,4,5,10) : [];
        if(targets.Length==0) throw new FormatException("接続先!A5   台を登録してください。");
        var names=new HashSet<string>();
        foreach(var t in targets) if(!names.Add(t.Get(0))) throw t.Bad(0,"台名が重複しています。");
        foreach(var r in cycles.Concat(events)) if(!names.Contains(r.Get(0))) throw r.Bad(0,"接続先にない台名です。");
        var keys=new HashSet<(string,string)>();
        foreach(var op in ops)
        {
            if(!names.Contains(op.Get(0))) throw op.Bad(0,"接続先にない台名です。");
            if(!keys.Add((op.Get(0),op.Get(1)))) throw op.Bad(1,"この台で操作名が重複しています。");
        }
        var eventKeys=events.Select(r=>(r.Get(0),r.Get(1))).ToHashSet();
        var sets=new Dictionary<(string,string,string),List<Field>>();
        foreach(var group in fields.GroupBy(f=>(f.Get(0),f.Get(1),f.Pick(2,"要求","応答","通知"))))
        {
            var (station,operation,direction)=group.Key;
            if(!(direction=="通知" ? eventKeys : keys).Contains((station,operation)))
                throw group.First().Bad(1,direction=="通知" ? "通知購読にない台名または通知名です。" : "台名と操作名を通信操作に合わせてください。");
            var ordered=new SortedDictionary<int,Field>();
            foreach(var f in group)
            {
                int order=f.Data.Length==10 ? f.Number :
                    group.Count()==1 && f.Data[10]=="" ? 1 : f.Int(10,1,65535);
                var field=new Field(f.Get(3),f.Get(4),f.Pick(5,"BE","LE"),f.Real(6,1),f.Real(7,0),
                    f.Data[9]=="" ? 0 : f.Int(9,1,65535),f.Data[8]=="" ? null : f.Data[8]);
                if(ordered.Values.Any(x=>x.Name==field.Name)) throw f.Bad(3,"同じ方向で項目名が重複しています。");
                if(!ordered.TryAdd(order,field)) throw f.Bad(10,"同じ操作・方向で並び順が重複しています。");
                try { PayloadCodec.Validate([field]); }
                catch(FormatException ex){throw f.Bad(4,ex.Message);}
            }
            sets.Add(group.Key,ordered.Values.ToList());
        }
        List<Station> stations=[];
        foreach(var t in targets)
        {
            string name=t.Get(0), mode=t.Pick(1,"模擬","実機","外部ループバック"), transport=t.Pick(2,"UDP","TCP","TCP-Listen");
            bool mock=mode=="模擬";
            foreach(int i in new[]{3,5})
            {
                string address=t.Get(i);
                if(!System.Net.IPAddress.TryParse(address,out var ip) || ip.GetAddressBytes().Length!=4 ||
                    address!=ip.ToString() || ip.GetAddressBytes()[0] is 0 or >=224 || System.Net.IPAddress.IsLoopback(ip)!=(mode!="実機"))
                    throw t.Bad(i,mode=="実機" ? "実機用の IPv4 を指定してください。" : "模擬・外部ループバックでは 127.0.0.1 などを指定してください。");
            }
            var pc=new Endpoint(t.Get(3),t.Int(4,1,65535),Convert.ToUInt16(t.Id(7),16),"0000","0000",1,"");
            List<Operation> actions=[];
            foreach(var r in ops.Where(o=>o.Data[0]==name))
            {
                string op=r.Get(1);
                var kind=r.Pick(5,"Request","NoReturn")=="Request" ? Kind.Request : Kind.NoReturn;
                var req=sets.GetValueOrDefault((name,op,"要求"))?.ToArray();
                var res=sets.GetValueOrDefault((name,op,"応答"))?.ToArray();
                var a=new Operation(op,r.Id(2,65534),r.Id(3,32767),(byte)r.Int(4,0,255),r.Body(7),kind,r.Body(6),req,res){ Hint=r.Data[8]=="" ? null : r.Data[8] };
                if(actions.Any(o=>o.ServiceId==a.ServiceId && o.MethodId==a.MethodId && o.Version==a.Version))
                    throw r.Bad(3,"サービスとメソッドと版が重複しています。");
                if(kind==Kind.NoReturn && (res!=null || a.ResponseHex!="")) throw r.Bad(5,"NoReturn に応答は指定できません。");
                if(!mock && a.ResponseHex!="") throw r.Bad(7,"模擬以外では模擬応答を消してください。");
                if(PayloadCodec.Decode(req,Operation.Hex(a.RequestHex)).Error!=null) throw r.Bad(6,"要求とデータ項目が一致しません。");
                if(mock && PayloadCodec.Decode(res,Operation.Hex(a.ResponseHex)).Error!=null) throw r.Bad(7,"模擬応答とデータ項目が一致しません。");
                actions.Add(a);
            }
            var periodic=ReadCycles(cycles.Where(r=>r.Data[0]==name).ToArray(),actions);
            var discovery=ReadEvents(events.Where(r=>r.Data[0]==name).ToArray(),actions,mock,transport,sets);
            var first=actions.FirstOrDefault() ?? throw t.Bad(0,"通信操作または通知購読を 1 件以上登録してください。");
            var ecu=new Endpoint(t.Get(5),t.Int(6,1,65535),513,first.ServiceId,first.MethodId,first.Version,
                first.ResponseHex,actions.Skip(1).ToArray(),first.Name,first.RequestFields,first.ResponseFields,first.RequestHex)
                {Hint=first.Hint,PrimaryKind=first.Type};
            stations.Add(new Station(name,mock,pc,ecu,transport,t.Int(8,10,120000),Discovery:discovery,
                Cyclic:periodic.Length>0 ? periodic : null,ExternalLoopback:mode=="外部ループバック"){ClientOnly=true});
        }
        return Station.Validate(stations.ToArray());
    }
}
