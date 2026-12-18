using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Runtime.Serialization.Json;

namespace LocalWatch {
    sealed class Step {
        public string Type;
        public int X, Y, Ms;
        public readonly List<ushort[]> Keys = new List<ushort[]>();
    }

    sealed class Target {
        public string Process;
        public Regex Title;
        public int Width,Height;
        public bool Cover, Mute, Watch;
        public XElement[] Pixels,Regions;
    }
    sealed class Rule {
        public Target Target;
        public string Source;
        public int Limit, MinScore, Samples, Votes, VerifyMs;
        public XElement Node;
        public string Name, Trigger, Process, State;
        public int Cooldown, HoldMs;
        public double Threshold;
        public bool Exists;
        public Regex Pattern;
        public readonly List<Step> Actions = new List<Step>();
        public bool Enabled {
            get { return Node.Element("enabled").Value == "true"; }
            set { Node.Element("enabled").Value = value ? "true" : "false"; }
        }
        public string Description {
            get {
                switch (Trigger) {
                    case "audio": return Process + "  < " + Threshold.ToString("G",CultureInfo.InvariantCulture) + "  ·  " + HoldMs/1000.0 + " 秒";
                    case "media": return State=="playing" ? "播放中" : State=="paused" ? "暂停" : "停止";
                    case "process": return Process + (Exists ? " 存在" : " 不存在");
                    default: return Pattern.ToString();
                }
            }
        }
    }

    // Keep the original tree for editing, so exporting never loses action order.
    sealed class Config {
        public static readonly string[] Sources = { "audio","media","process","window" };
        public static readonly string[] Labels = { "进程音频","系统媒体","进程存在","窗口标题" };
        public const int MaxBytes = 524288;
        public int Poll {
            get { return Int(root,"pollMs",20,60000); }
            set { root.Element("pollMs").Value=value.ToString(CultureInfo.InvariantCulture); }
        }
        public readonly List<Rule> Rules = new List<Rule>();
        public bool PreventSleep {
            get { return Bool(root,"preventSleep"); }
            set { root.Element("preventSleep").Value=value?"true":"false"; }
        }
        XElement root;
        public bool Active(string key) { return root.Element("sources").Element(key).Value=="true"; }
        public void SetActive(string key, bool yes) { root.Element("sources").Element(key).Value = yes?"true":"false"; }
        public bool Armed(Rule r) { return r.Enabled && Active(r.Trigger) && (r.Trigger!="audio" || Active("media")); }

        static void Check(bool ok, string message) {
            if (!ok) throw new FormatException(message);
        }
        static XElement Field(XElement obj, string name, string type) {
            var n = obj.Element(name);
            Check(n!=null && (string)n.Attribute("type")==type, "字段 "+name+" 必须为 "+type);
            return n;
        }
        static void Fields(XElement n, params string[] names) {
            Check((string)n.Attribute("type")=="object", "需要 JSON 对象");
            var remaining = new HashSet<string>(names);
            foreach(var c in n.Elements())
                Check(remaining.Remove(c.Name.ToString()),"未知或重复字段 "+c.Name.LocalName);
            Check(remaining.Count==0,"缺少字段 "+String.Join(", ",remaining));
        }
        static string Str(XElement n, string key, int max) {
            var s = Field(n,key,"string").Value;
            Check(!String.IsNullOrWhiteSpace(s) && s.Length<=max && !s.Any(Char.IsControl),key+" 不能为空、含控制字符或超过 "+max+" 字符");
            return s;
        }
        static bool Bool(XElement n, string key) {
            var s = Field(n,key,"boolean").Value;
            Check(s=="true" || s=="false",key+" 需要布尔值");
            return s=="true";
        }
        static int Int(XElement n, string key, int min, int max) {
            int x;
            Check(Int32.TryParse(Field(n,key,"number").Value, NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out x)
                && x>=min && x<=max,key+" 需要整数 "+min+" 至 "+max);
            return x;
        }
        static double Number(XElement n,string key,double min,double max) {
            double x;
            Check(Double.TryParse(Field(n,key,"number").Value, NumberStyles.Float,CultureInfo.InvariantCulture,out x)
                && x>=min && x<=max,key+" 需要数值 "+min+" 至 "+max);
            return x;
        }
        static XElement[] Items(XElement n,string key,int max) {
            var items = Field(n,key,"array").Elements().ToArray();
            Check(items.Length>=1 && items.Length<=max,key+" 需要 1 至 "+max+" 项");
            return items;
        }
        static Step ParseStep(XElement n) {
            var a = new Step { Type=Str(n,"type",16) };
            switch (a.Type) {
                case "click":
                    Fields(n,"type","x","y");
                    a.X=Int(n,"x",0,32767);
                    a.Y=Int(n,"y",0,32767);
                    break;
                case "wait":
                    Fields(n,"type","ms");
                    a.Ms=Int(n,"ms",1,86400000);
                    break;
                case "keys":
                    Fields(n,"type","sequence");
                    foreach(var k in Items(n,"sequence",128)) {
                        Check((string)k.Attribute("type")=="string" && k.Value.Length<=64,"sequence 需要按键名称");
                        a.Keys.Add(Input.Parse(k.Value));
                    }
                    break;
                default: throw new FormatException("动作仅支持 click、keys、wait");
            }
            return a;
        }
        static Target ParseTarget(XElement n) {
            Fields(n,"process","titlePattern","width","height","cover","mute","watchWindows","pixels","regions");
            var name=Str(n,"process",255);
            if(name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)) name=name.Substring(0,name.Length-4);
            Check(name.Length>0 && name.Trim()==name && name.IndexOfAny(Path.GetInvalidFileNameChars())<0,"目标进程名无效");
            var t=new Target {Process=name,Width=Int(n,"width",1,32768),Height=Int(n,"height",1,32768),
                Cover=Bool(n,"cover"),Mute=Bool(n,"mute"),Watch=Bool(n,"watchWindows"),
                Pixels=Items(n,"pixels",32),Regions=Items(n,"regions",16)};
            try { t.Title=new Regex(Str(n,"titlePattern",512),RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(40)); }
            catch(ArgumentException) { throw new FormatException("目标标题正则无效"); }
            foreach(var p in t.Pixels) {
                Fields(p,"x","y","rgb","tolerance");
                Int(p,"x",0,t.Width-1); Int(p,"y",0,t.Height-1); Int(p,"tolerance",0,255);
                Check(Regex.IsMatch(Str(p,"rgb",7),"^#[0-9a-fA-F]{6}$"),"颜色格式为 #RRGGBB");
            }
            foreach(var p in t.Regions) {
                Fields(p,"x","y","width","height","sha256");
                int x=Int(p,"x",0,t.Width-1),y=Int(p,"y",0,t.Height-1);
                Int(p,"width",1,Math.Min(512,t.Width-x)); Int(p,"height",1,Math.Min(512,t.Height-y));
                Check(Regex.IsMatch(Str(p,"sha256",64),"^[0-9a-fA-F]{64}$"),"sha256 需要 64 位十六进制");
            }
            return t;
        }
        static Rule ParseRule(XElement n) {
            var fields=new List<string>{"name","enabled","trigger","condition","actions","cooldownMs","maxTriggers"};
            if(n.Element("target")!=null) fields.Add("target");
            Fields(n,fields.ToArray());
            var r = new Rule { Node=n, Name=Str(n,"name",60), Trigger=Str(n,"trigger",16), Cooldown=Int(n,"cooldownMs",0,86400000) };
            r.Limit=Int(n,"maxTriggers",1,100000);
            if(n.Element("target")!=null) r.Target=ParseTarget(n.Element("target"));
            Bool(n,"enabled");
            var c=Field(n,"condition","object");
            if(r.Trigger=="audio" || r.Trigger=="process") {
                var p=Str(c,"process",255);
                if(p.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)) p=p.Substring(0,p.Length-4);
                Check(p.Length>0 && p==p.Trim() && p.IndexOfAny(Path.GetInvalidFileNameChars())<0,"process 请填写进程文件名");
                r.Process=p;
            }
            switch(r.Trigger) {
                case "audio":
                    Fields(c,"process","threshold","seconds","mediaSource","minConfidence","samples","votes","verifyMs");
                    r.Source=Str(c,"mediaSource",512);
                    r.MinScore=Int(c,"minConfidence",1,100);
                    r.Samples=Int(c,"samples",2,64);
                    r.Votes=Int(c,"votes",2,r.Samples);
                    r.VerifyMs=Int(c,"verifyMs",1000,300000);
                    r.Threshold=Number(c,"threshold",0.000001,1);
                    r.HoldMs=(int)Math.Ceiling(Number(c,"seconds",0.001,86400)*1000);
                    break;
                case "process":
                    Fields(c,"process","exists");
                    r.Exists=Bool(c,"exists");
                    break;
                case "media":
                    Fields(c,"state");
                    r.State=Str(c,"state",16);
                    Check(new[]{"playing","paused","stopped"}.Contains(r.State),"state 需要 playing、paused 或 stopped");
                    break;
                case "window":
                    Fields(c,"pattern");
                    try { r.Pattern=new Regex(Str(c,"pattern",512),RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(40)); }
                    catch(ArgumentException) { throw new FormatException("pattern 正则无效"); }
                    break;
                default: throw new FormatException("未知 trigger");
            }
            foreach(var a in Items(n,"actions",128)) r.Actions.Add(ParseStep(a));
            foreach(var a in r.Actions.Where(x=>x.Type!="wait")) {
                Check(r.Target!=null,"点击或按键必须设置 target 和视觉基准");
                Check(a.X<r.Target.Width && a.Y<r.Target.Height,"坐标超出标定窗口");
            }
            return r;
        }
        public static Config Parse(string json) {
            var data = new UTF8Encoding(false,true).GetBytes(json.TrimStart('\uFEFF'));
            Check(data.Length<=MaxBytes,"配置超过 512 KiB");
            var cfg = new Config();
            var q = new XmlDictionaryReaderQuotas { MaxDepth=16, MaxStringContentLength=4096, MaxArrayLength=MaxBytes, MaxNameTableCharCount=16384 };
            using(var reader=JsonReaderWriterFactory.CreateJsonReader(data,q)) cfg.root=XElement.Load(reader);
            Fields(cfg.root,"version","pollMs","preventSleep","sources","rules");
            Int(cfg.root,"version",3,3);
            Bool(cfg.root,"preventSleep");
            cfg.Poll=Int(cfg.root,"pollMs",20,60000);
            var switches=Field(cfg.root,"sources","object");
            Fields(switches,Sources);
            foreach(string s in Sources) Bool(switches,s);
            foreach(var n in Items(cfg.root,"rules",128)) {
                try { cfg.Rules.Add(ParseRule(n)); }
                catch(FormatException e) { throw new FormatException("第 "+(cfg.Rules.Count+1)+" 条规则 · "+e.Message); }
            }
            foreach(var r in cfg.Rules.Where(rule=>rule.Trigger=="audio"))
                Check(r.VerifyMs>=2*cfg.Poll,"verifyMs 至少为轮询间隔的两倍");
            return cfg;
        }
        public string Json() {
            var list=root.Element("rules");
            list.RemoveNodes();
            foreach(var r in Rules) list.Add(r.Node);
            using(var buf=new MemoryStream()) {
                using(var writer=JsonReaderWriterFactory.CreateJsonWriter(buf,Encoding.UTF8,false,true,"  "))
                    root.WriteTo(writer);
                return Encoding.UTF8.GetString(buf.ToArray());
            }
        }
        public static Config Sample() {
            return Parse("{\n  \"version\": 3,\n  \"pollMs\": 200,\n  \"preventSleep\": false,\n  \"sources\": {\n    \"audio\": true,\n    \"media\": true,\n    \"process\": false,\n    \"window\": false\n  },\n  \"rules\": [\n    {\n      \"name\": \"片尾静默 5 秒后点击\",\n      \"enabled\": true,\n      \"trigger\": \"audio\",\n      \"condition\": {\n        \"process\": \"sample.exe\",\n        \"threshold\": 0.01,\n        \"seconds\": 5,\n        \"mediaSource\": \"CALIBRATE\",\n        \"minConfidence\": 75,\n        \"samples\": 5,\n        \"votes\": 4,\n        \"verifyMs\": 10000\n      },\n      \"actions\": [\n        {\n          \"type\": \"click\",\n          \"x\": 400,\n          \"y\": 300\n        }\n      ],\n      \"cooldownMs\": 10000,\n      \"maxTriggers\": 1,\n      \"target\": {\n        \"process\": \"sample.exe\",\n        \"titlePattern\": \".+\",\n        \"width\": 1000,\n        \"height\": 700,\n        \"cover\": true,\n        \"mute\": false,\n        \"watchWindows\": true,\n        \"pixels\": [\n          {\n            \"x\": 400,\n            \"y\": 300,\n            \"rgb\": \"#306090\",\n            \"tolerance\": 12\n          }\n        ],\n        \"regions\": [\n          {\n            \"x\": 375,\n            \"y\": 280,\n            \"width\": 48,\n            \"height\": 32,\n            \"sha256\": \"0000000000000000000000000000000000000000000000000000000000000000\"\n          }\n        ]\n      }\n    },\n    {\n      \"name\": \"媒体暂停后等待\",\n      \"enabled\": false,\n      \"trigger\": \"media\",\n      \"condition\": {\n        \"state\": \"paused\"\n      },\n      \"actions\": [\n        {\n          \"type\": \"wait\",\n          \"ms\": 500\n        }\n      ],\n      \"cooldownMs\": 2000,\n      \"maxTriggers\": 1\n    },\n    {\n      \"name\": \"进程出现后发送按键\",\n      \"enabled\": false,\n      \"trigger\": \"process\",\n      \"condition\": {\n        \"process\": \"sample.exe\",\n        \"exists\": true\n      },\n      \"actions\": [\n        {\n          \"type\": \"wait\",\n          \"ms\": 300\n        },\n        {\n          \"type\": \"keys\",\n          \"sequence\": [\n            \"CTRL+SHIFT+A\",\n            \"TAB\",\n            \"ENTER\"\n          ]\n        }\n      ],\n      \"cooldownMs\": 5000,\n      \"maxTriggers\": 1,\n      \"target\": {\n        \"process\": \"sample.exe\",\n        \"titlePattern\": \".+\",\n        \"width\": 1000,\n        \"height\": 700,\n        \"cover\": false,\n        \"mute\": false,\n        \"watchWindows\": true,\n        \"pixels\": [\n          {\n            \"x\": 400,\n            \"y\": 300,\n            \"rgb\": \"#306090\",\n            \"tolerance\": 12\n          }\n        ],\n        \"regions\": [\n          {\n            \"x\": 375,\n            \"y\": 280,\n            \"width\": 48,\n            \"height\": 32,\n            \"sha256\": \"0000000000000000000000000000000000000000000000000000000000000000\"\n          }\n        ]\n      }\n    },\n    {\n      \"name\": \"标题匹配后等待\",\n      \"enabled\": false,\n      \"trigger\": \"window\",\n      \"condition\": {\n        \"pattern\": \"^任务\\\\s*完成$\"\n      },\n      \"actions\": [\n        {\n          \"type\": \"wait\",\n          \"ms\": 1000\n        }\n      ],\n      \"cooldownMs\": 3000,\n      \"maxTriggers\": 1\n    }\n  ]\n}\n");
        }
        public static Config Read(string path) {
            Check(new FileInfo(path).Length<=MaxBytes,"配置超过 512 KiB");
            return Parse(File.ReadAllText(path,new UTF8Encoding(false,true)));
        }
        public void Save(string path) {
            var json=Json();
            Parse(json);
            Check(Encoding.UTF8.GetByteCount(json)<=MaxBytes,"格式化后配置超过 512 KiB");
            var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.WriteAllText(tmp,json,new UTF8Encoding(false));
                if(File.Exists(path)) File.Replace(tmp,path,null);
                else File.Move(tmp,path);
            } finally { if(File.Exists(tmp)) File.Delete(tmp); }
        }
    }
}
