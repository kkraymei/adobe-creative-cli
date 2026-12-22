using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Map = System.Collections.Generic.Dictionary<string, object>;

// Import as a plan, so photos made elsewhere (for example by IEDT) enter the catalog only after approval.
//   adobe lr import --path D:\Out [--collection 名称] --plan p.json   lists the files and their hashes
//   adobe lr apply p.json --apply      re-checks the files, imports, records the IDs that are new to the catalog
//   adobe lr rollback p.json --apply   removes exactly those photos from the catalog; files stay on disk
// When the CLI stops waiting before Lightroom answers, the receipt says "unknown": Lightroom may still import everything.
// Rollback then waits for Lightroom to be free and finds the photos by path (see RollbackImport).
internal static partial class Plans {
    const int SettleStepMs=2000,SettleLimitMs=60000;
    // Seen live for small JPEGs: 3.7 s per photo, 10.4 s with Premiere loading the machine; removal under 1 s.
    const int PhotoBaseSeconds=60,PerPhotoSeconds=30;
    // How long to wait for one import or removal call. An explicit --timeout wins. Waiting long costs nothing when
    // Lightroom answers sooner, and the bridge stops early if Lightroom exits or shows a dialog.
    internal static int PhotoSeconds(int count,int seconds,bool timed){
        return timed?seconds:Math.Max(seconds,PhotoBaseSeconds+PerPhotoSeconds*count);
    }
    static readonly string[] ImportExtensions={".arw",".cr2",".cr3",".crw",".nef",".nrw",".raf",".orf",".rw2",".pef",".srw",".dng",
        ".jpg",".jpeg",".tif",".tiff",".png",".psd",".psb",".heic",".heif",".avif",".jxl"};

    // The files import_photos would take from this path: one file, or supported files under a folder (recursive).
    internal static List<string> ImportFiles(string source){
        if(File.Exists(source))return new List<string>{source};
        Check(Directory.Exists(source),"找不到导入路径: "+source);
        return Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories)
            .Where(f=>ImportExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            .OrderBy(f=>f,StringComparer.OrdinalIgnoreCase).ToList();
    }

    // --files: one path per line (# comments), or the JSON result of an earlier command (outputs/files/paths);
    // "-" reads standard input. Flow passes ${step.outputs} this way, e.g. the JPEGs ps batch just wrote.
    internal static List<string> ReadFileList(string list){
        string text=list=="-"?Console.In.ReadToEnd():File.ReadAllText(Path.GetFullPath(list),Encoding.UTF8);
        var files=new List<string>();
        string trimmed=text.TrimStart('\uFEFF',' ','\t','\r','\n');
        if(trimmed.StartsWith("{")){
            var doc=Json.Parse(trimmed);
            var rows=(Json.Get(doc,"outputs")??Json.Get(doc,"files")??Json.Get(doc,"paths")) as IList;
            Check(rows!=null,"清单 JSON 里没有 outputs、files 或 paths。");
            foreach(var r in rows)if(r is string)files.Add((string)r);
        } else {
            foreach(var line in text.Split('\n')){
                var s=line.Trim().TrimStart('\uFEFF');
                if(s.Length>0&&!s.StartsWith("#"))files.Add(s);
            }
        }
        files=files.Select(f=>Path.GetFullPath(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Check(files.Count>0,"清单为空: "+list);
        var missing=files.Where(f=>!File.Exists(f)).Select(Path.GetFileName).Take(5).ToList();
        Check(missing.Count==0,"清单中的文件不存在: "+String.Join(", ",missing));
        return files;
    }

    // import_photos takes a whole folder, so a list is accepted only when it is exactly that folder's photos.
    // This keeps an import of fresh outputs from also pulling in older files left beside them.
    internal static string FolderOfList(List<string> files){
        var dirs=files.Select(f=>Path.GetDirectoryName(f).TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Check(dirs.Count==1,"清单中的文件须在同一个文件夹里，现在分布在 "+dirs.Count+" 个文件夹。");
        var bad=files.Where(f=>!ImportExtensions.Contains(Path.GetExtension(f).ToLowerInvariant())).Select(Path.GetFileName).Take(5).ToList();
        Check(bad.Count==0,"Lightroom 不导入这些文件: "+String.Join(", ",bad));
        var extra=ImportFiles(dirs[0]).Where(f=>!files.Contains(f,StringComparer.OrdinalIgnoreCase)).Select(Path.GetFileName).ToList();
        Check(extra.Count==0,"文件夹 "+dirs[0]+" 里还有清单之外的照片（"+String.Join(", ",extra.Take(5))+(extra.Count>5?" 等 "+extra.Count+" 个":"")+
            "），导入会一并带入，未生成计划。请让成品输出到一个新的空文件夹。");
        return dirs[0];
    }

    // Regular and smart collections as list_collections names them ("Set / Name" for nested ones).
    static List<Map> ListCollections(Bridge lr,string catalog){
        var all=new List<Map>();
        for(int offset=0;;offset+=100){
            var r=lr.Call("list_collections",new Map{{"limit",100},{"offset",offset}},catalog);
            var rows=Json.Get(r,"collections") as IList;
            if(rows!=null)all.AddRange(rows.OfType<Map>());
            if(!true.Equals(Json.Get(r,"has_more"))||rows==null||rows.Count==0)return all;
        }
    }

    // How the plugin's import resolves collection_name: an exact listed path first, else an exact bare name of a
    // nested collection. Returns the matches, so the caller can tell missing, ambiguous and smart apart.
    static List<Map> MatchCollection(List<Map> all,string name){
        var byPath=all.Where(c=>(Json.Get(c,"name") as string)==name).ToList();
        if(byPath.Count>0)return byPath;
        return all.Where(c=>{var n=Json.Get(c,"name") as string;int i=n==null?-1:n.LastIndexOf(" / ",StringComparison.Ordinal);
            return i>=0&&n.Substring(i+3)==name;}).ToList();
    }

    // true when the plan must create the collection; false when it already exists and can take photos.
    static bool CheckCollection(Bridge lr,string catalog,string name){
        Check(name.Trim().Length>0&&name==name.Trim(),"收藏夹名称不能为空，首尾也不能有空格。");
        var all=ListCollections(lr,catalog);
        var hits=MatchCollection(all,name);
        Check(hits.Count<=1,"有 "+hits.Count+" 个收藏夹叫 "+name+"，请用 list_collections 中的完整路径。");
        if(hits.Count==1){
            Check(!true.Equals(Json.Get(hits[0],"isSmartCollection")),"智能收藏夹不能手动加入照片: "+name);
            return false;
        }
        // Only a top-level collection is created; a nested path would also create sets that rollback must not guess about.
        Check(name.IndexOf(" / ",StringComparison.Ordinal)<0,"收藏夹 "+name+" 不存在。计划只会新建顶层收藏夹，嵌套路径请先在 Lightroom 中建好。");
        var clash=all.Select(c=>Json.Get(c,"name") as string).FirstOrDefault(n=>n!=null&&n.IndexOf(" / ",StringComparison.Ordinal)<0&&
            String.Equals(n,name,StringComparison.OrdinalIgnoreCase));
        Check(clash==null,"已有仅大小写不同的收藏夹 "+clash+"，Lightroom 不允许再建，请改用原名。");
        return true;
    }

    internal static int CreateImport(string file,string source,string collection,Bridge lr){
        source=Path.GetFullPath(source).TrimEnd('\\');
        var files=ImportFiles(source);
        Check(files.Count>0,"导入路径中没有可导入的照片: "+source);
        Check(files.Count<=3000,"单个计划最多 3000 张，请拆分。");
        var catalog=Json.Get(lr.Call("get_catalog_info",new Map()),"path") as string;
        Check(!String.IsNullOrEmpty(catalog),"无法确定当前目录。");
        var parameters=new Map{{"source_path",source}};
        bool create=false;
        if(collection!=null){
            // import_photos refuses a collection that does not exist yet (seen live), so the plan creates it.
            create=CheckCollection(lr,catalog,collection);
            parameters["collection_name"]=collection;
        }
        var doc=new Map{
            {"kind","lr-plan"},{"version",1},{"created",DateTime.UtcNow.ToString("o")},
            {"expires",DateTime.UtcNow.Add(Approval.Lifetime).ToString("o")},
            {"catalog",catalog},{"op","import"},{"tool","import_photos"},{"parameters",parameters},
            {"items",files.Select(f=>new Map{{"path",f},{"filename",Path.GetFileName(f)},{"sha256",Approval.HashFile(f)}}).ToList()}};
        if(create)doc["create_collection"]=collection;
        string path=Path.GetFullPath(file);
        string digest=Approval.WritePlan(path,Json.Encode(doc));
        Console.WriteLine(Json.Encode(new {plan=path,sha256=digest,code=digest.Substring(0,Approval.CodeLength),status="pending",
            op="import",count=files.Count,parameters,create_collection=create?collection:null,next="批准后运行: adobe lr apply \""+path+"\" --apply"}));
        return 0;
    }

    static string ImportSummary(Map plan){
        var p=(Map)plan["parameters"];
        var items=Items(plan);
        var s=new StringBuilder();
        s.AppendLine("Lightroom 计划  import  共 "+items.Count+" 个文件");
        s.AppendLine("目录      "+plan["catalog"]);
        s.AppendLine("导入      "+p["source_path"]+"（原位导入，不复制、不移动文件）");
        bool create=plan.ContainsKey("create_collection");
        if(p.ContainsKey("collection_name"))s.AppendLine("收藏夹    "+p["collection_name"]+(create?"（不存在，执行时新建为顶层收藏夹）":"（已存在）"));
        s.AppendLine("回滚会把本次新导入的照片从目录移除，文件保留在磁盘上"+(create?"；本计划新建的收藏夹届时若没有计划之外的照片，一并删除。":"。"));
        foreach(var it in items.Take(Shown))s.AppendLine("  "+it["filename"]);
        if(items.Count>Shown)s.AppendLine("  …另 "+(items.Count-Shown)+" 个，完整列表见计划文件");
        return s.ToString().TrimEnd();
    }

    // name -> id for the planned files, per folder. A folder Lightroom does not know yet resolves nothing.
    static Dictionary<string,string> ResolveImported(Bridge lr,IEnumerable<string> files,string catalog){
        var found=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var g in files.GroupBy(f=>Path.GetDirectoryName(f),StringComparer.OrdinalIgnoreCase)){
            Map r;
            try{r=lr.Call("resolve_photo_ids",new Map{{"file_names",g.Select(Path.GetFileName).ToList()},{"folder_path",g.Key}},catalog);}
            catch(HostDialogException){throw;} // 弹窗文字里可能也有“文件夹”，不能当成没找到
            catch(Exception e){
                if(e.Message.IndexOf("folder",StringComparison.OrdinalIgnoreCase)>=0||e.Message.IndexOf("文件夹",StringComparison.Ordinal)>=0)continue;
                throw;
            }
            var resolved=Json.Get(r,"resolved") as Map;
            Check(!Cli.NonEmpty(Json.Get(r,"ambiguous")),"同名照片无法区分: "+Json.Encode(Json.Get(r,"ambiguous")));
            if(resolved==null)continue;
            foreach(var f in g){
                object id;
                var hit=resolved.FirstOrDefault(kv=>String.Equals(kv.Key,Path.GetFileName(f),StringComparison.OrdinalIgnoreCase));
                if(hit.Key!=null&&(id=hit.Value)!=null)found[f]=Id(id);
            }
        }
        return found;
    }

    static int ApplyImport(string file,int seconds,bool timed){
        string path=Path.GetFullPath(file);
        var plan=Load(path);
        var p=(Map)plan["parameters"];
        var files=Items(plan).Select(it=>(string)it["path"]).ToList();
        string source=(string)p["source_path"];
        // The folder must hold exactly the planned files, unchanged: import_photos takes the whole folder.
        var now=ImportFiles(source);
        Check(now.SequenceEqual(files,StringComparer.OrdinalIgnoreCase),"导入路径中的文件与计划不符（有增减），未执行。请重新生成计划。");
        var changed=Items(plan).Where(it=>Approval.HashFile((string)it["path"])!=(string)it["sha256"]).Select(it=>(string)it["filename"]).ToList();
        Check(changed.Count==0,"计划生成后这些文件已被修改，未执行: "+String.Join(",",changed.Take(20)));
        using(var lr=new Bridge(seconds)){
            string catalog=Catalog(lr,plan);
            var before=ResolveImported(lr,files,catalog);
            string digest=Approval.Claim(path,Expires(plan));
            var receipt=new Map{{"status","running"},{"digest",digest},{"op","import"},{"catalog",catalog},{"started",DateTime.UtcNow.ToString("o")},
                {"already_ids",before.Values.ToList()},{"imported_ids",new List<string>()},{"import_sent",false}};
            int code=0;
            var ids=new List<string>();
            // sent: import_photos may have run. answered: it has ended. listed: the receipt holds the IDs it added.
            bool sent=false,answered=false,listed=false;
            Action list=()=>{
                var after=ResolveImported(lr,files,catalog);
                ids=files.Where(after.ContainsKey).Select(f=>after[f]).ToList();
                var imported=after.Where(kv=>!before.ContainsKey(kv.Key)).Select(kv=>kv.Value).ToList();
                receipt["imported_ids"]=imported;
                receipt["ids"]=ids;
                receipt["not_in_catalog"]=files.Where(f=>!after.ContainsKey(f)).ToList();
                listed=true;
                if(imported.Count==0)return;
                // Lightroom finishes initializing new photos after import_photos returns (seen live: the last
                // photo's settings changed seconds later). Record the state only once it stops changing, so the
                // next plan and this plan's rollback do not see that as an edit.
                var watch=System.Diagnostics.Stopwatch.StartNew();
                var state=Capture(lr,"import",imported,catalog);
                while(true){
                    System.Threading.Thread.Sleep(SettleStepMs);
                    var again=Capture(lr,"import",imported,catalog);
                    bool same=imported.All(id=>again[id].Print==state[id].Print);
                    state=again;
                    if(same)break;
                    if(watch.ElapsedMilliseconds>SettleLimitMs){receipt["settle_timeout"]=true;break;}
                }
                receipt["settle_ms"]=watch.ElapsedMilliseconds;
                receipt["after"]=imported.ToDictionary(id=>id,id=>(object)state[id].Print);
            };
            try{
                string create=Json.Get(plan,"create_collection") as string;
                if(create!=null){
                    // Re-checked now: someone may have made it since the plan. Only a collection this run made is ours to delete.
                    if(CheckCollection(lr,catalog,create)){
                        var c=lr.Call("create_collection",new Map{{"name",create}},catalog);
                        Check(true.Equals(Json.Get(c,"success")),"Lightroom 未能新建收藏夹: "+Json.Encode(c));
                        receipt["created_collection"]=create;
                    } else receipt["collection_existed"]=create;
                }
                int wait=PhotoSeconds(files.Count,seconds,timed);
                if(wait>600)Cli.Note("正在导入 "+files.Count+" 个文件，最长等待 "+wait+" 秒。请不要中断；万一中断，等 Lightroom 完成后仍可用 adobe lr rollback 移除。");
                // Saved before sending, so a rollback can still find the photos if this process is killed while waiting.
                receipt["import_sent"]=true;
                Approval.WriteReceipt(path,Json.Encode(receipt));
                sent=true;
                Map r;
                try{r=lr.Call("import_photos",new Map(p),catalog,wait);}
                catch(HostDialogException){throw;}
                catch(HostBusyException){throw;}
                catch(IOException){
                    // The plugin answered with an error. Photos added before it are still in the catalog.
                    answered=true;list();throw;
                }
                answered=true;
                receipt["report"]=r;
                list();
                var missing=((IList)receipt["not_in_catalog"]).Cast<string>().ToList();
                if(!true.Equals(Json.Get(r,"success"))||Cli.NonEmpty(Json.Get(r,"failed"))||missing.Count>0){
                    receipt["status"]="failed";receipt["error"]="Lightroom 未导入全部文件: "+Json.Encode(missing.Select(Path.GetFileName).Take(20));code=3;
                } else receipt["status"]="applied";
                if(code==0&&p.ContainsKey("collection_name")){
                    // The photos must now be in the collection; added_to_collection alone would not show which ones.
                    var inside=CollectionIds(lr,(string)p["collection_name"],catalog);
                    var outside=ids.Where(id=>!inside.Contains(id)).ToList();
                    receipt["collection_count"]=inside.Count;
                    if(outside.Count>0){receipt["status"]="failed";receipt["error"]="这些照片不在收藏夹中: "+String.Join(",",outside.Take(20));code=3;}
                }
                receipt["verified"]=code==0;
            }catch(Exception e){
                // Never picked up: nothing was imported. Otherwise, without a list of IDs, the outcome is unknown, not failed.
                bool never=!answered&&(e is HostBusyException||e is NoReplyException&&!((NoReplyException)e).Delivered||
                    e is HostDialogException&&!((HostDialogException)e).Delivered);
                if(never)receipt["import_sent"]=false;
                receipt["status"]=sent&&!listed&&!never?"unknown":"failed";
                receipt["error"]=e.Message;receipt["verified"]=false;code=3;
            }
            bool unknown="unknown".Equals(receipt["status"]);
            receipt["finished"]=DateTime.UtcNow.ToString("o");
            Approval.WriteReceipt(path,Json.Encode(receipt));
            Console.WriteLine(Json.Encode(new Map{{"success",code==0},{"plan",path},{"status",receipt["status"]},{"count",files.Count},
                {"imported",unknown?null:(object)((IList)receipt["imported_ids"]).Count},{"already_in_catalog",before.Count},{"error",Json.Get(receipt,"error")},
                {"collection",Json.Get(p,"collection_name")},{"created_collection",Json.Get(receipt,"created_collection")},{"collection_count",Json.Get(receipt,"collection_count")},
                {"ids",String.Join(",",ids)},{"rollback","adobe lr rollback \""+path+"\" --apply"}}));
            if(unknown)Cli.Fail("导入结果未知："+receipt["error"]+" Lightroom 可能仍在导入，请不要重新导入。等它完成后核对收藏夹；要撤销时运行 adobe lr rollback，它会按路径找回本次导入的照片，Lightroom 仍在忙时会拒绝且不消耗回滚机会。");
            else if(code!=0)Cli.Fail("导入未完全成功，回执见 "+path+Approval.AppliedSuffix+"。可用 adobe lr rollback 移除已导入的照片。");
            return code;
        }
    }

    static HashSet<string> CollectionIds(Bridge lr,string name,string catalog){
        return new HashSet<string>(CollectionRows(lr,name,catalog).Select(row=>Id(Json.Get(row,"id"))));
    }
    // revision: also ask for lastEditTime and editCount.
    static List<Map> CollectionRows(Bridge lr,string name,string catalog,bool revision=false){
        var all=new List<Map>();
        for(int offset=0;;offset+=500){
            var args=new Map{{"collection_name",name},{"limit",500},{"offset",offset}};
            if(revision)args["include_revision"]=true;
            var r=lr.Call("get_collection_photos",args,catalog);
            var rows=Json.Get(r,"photos") as IList;
            if(rows!=null)all.AddRange(rows.OfType<Map>());
            if(!true.Equals(Json.Get(r,"has_more"))||rows==null||rows.Count==0)return all;
        }
    }

    // True when the photos this import added were never listed: the CLI gave up or was killed while Lightroom went on.
    static bool OutcomeUnknown(Map plan,Map receipt){
        string status=Json.Get(receipt,"status") as string;
        if(status=="unknown"||status=="running")return status=="unknown"||true.Equals(Json.Get(receipt,"import_sent"));
        // Receipts written before "unknown" existed. Only a timeout of import_photos itself counts: when creating
        // the collection timed out, the receipt names neither a created nor an existing collection.
        var error=Json.Get(receipt,"error") as string;
        return status=="failed"&&!receipt.ContainsKey("import_sent")&&!receipt.ContainsKey("ids")&&error!=null&&error.StartsWith("No reply.",StringComparison.Ordinal)&&
            (!plan.ContainsKey("create_collection")||receipt.ContainsKey("created_collection")||receipt.ContainsKey("collection_existed"));
    }

    // Photos without a recorded after-state may be removed only on positive evidence that nobody edited them since the
    // import: Lightroom's own edit counter and edit time are both still zero, and no rating, flag, label, keyword, text
    // or virtual copy is present. Seen in LrC 15.2 catalogs: 0 after import and after exports, 1 or more after develop
    // edits. The plugin returns the counters only for photos in a collection, so without one this cannot be shown.
    // Returns id -> reason for every photo that does not pass.
    static Dictionary<string,string> MaybeEdited(Bridge lr,Map plan,List<string> ids,string catalog){
        var why=new Dictionary<string,string>();
        var name=Json.Get((Map)plan["parameters"],"collection_name") as string;
        var rows=new Dictionary<string,Map>();
        if(name!=null&&MatchCollection(ListCollections(lr,catalog),name).Count==1)
            foreach(var row in CollectionRows(lr,name,catalog,true))rows[Id(Json.Get(row,"id"))]=row;
        foreach(var id in ids){
            if(!rows.ContainsKey(id)){why[id]="没有编辑计数（不在本计划的收藏夹中）";continue;}
            object count=Json.Get(rows[id],"editCount"),time=Json.Get(rows[id],"lastEditTime");
            if(count==null)why[id]="Lightroom 没有返回编辑计数";
            else if(Num(count)!=0||Num(time)!=0)why[id]="导入后编辑过";
        }
        var read=new HashSet<string>();
        for(int i=0;i<ids.Count;i+=100){
            var r=lr.Call("get_photo_metadata",new Map{{"photo_ids",ids.Skip(i).Take(100).ToList()}},catalog);
            foreach(Map m in (IList)(Json.Get(r,"photos")??new List<object>())){
                string label=Json.Get(m,"colorLabel") as string,id=Id(Json.Get(m,"id"));
                read.Add(id);
                if(why.ContainsKey(id))continue;
                if(Num(Json.Get(m,"rating"))!=0||Num(Json.Get(m,"pickStatus"))!=0||
                    !String.IsNullOrEmpty(label)&&label!="none"&&label!="gray")why[id]="有星级、旗标或色标";
                else if(Cli.NonEmpty(Json.Get(m,"keywords"))||new[]{"title","caption","headline"}.Any(k=>!String.IsNullOrWhiteSpace(Json.Get(m,k) as string)))
                    why[id]="有关键字或说明文字";
                else if(Cli.NonEmpty(Json.Get(Json.Get(m,"virtualCopy") as Map,"copyIds")))why[id]="有虚拟副本";
            }
        }
        foreach(var id in ids)if(!read.Contains(id)&&!why.ContainsKey(id))why[id]="没有读到元数据";
        return why;
    }

    static int RollbackImport(string file,bool force,int seconds,bool timed){
        string path=Path.GetFullPath(file);
        var plan=Load(path);
        Approval.ReadReceipt(path);
        Check(!force||Approval.Interactive,"--force 只能由你本人在终端使用。");
        var files=Items(plan).Select(it=>(string)it["path"]).ToList();
        using(var lr=new Bridge(seconds)){
            // The bridge refuses while Lightroom still works on an earlier request or another lr command waits for one,
            // so past this call the import has ended. Nothing is claimed yet: a refusal here can simply be retried.
            string catalog=Catalog(lr,plan);
            var receipt=Json.Parse(Approval.ReadReceipt(path)); // read only now: the import may have just finished writing it
            bool unknown=OutcomeUnknown(plan,receipt);
            Check(unknown||!"running".Equals(Json.Get(receipt,"status")),"计划执行被中断，回执没有记录是否已发出导入，先在 Lightroom 中核对。");
            var ids=((IList)(Json.Get(receipt,"imported_ids")??new List<object>())).Cast<object>().Select(Id).ToList();
            var after=Json.Get(receipt,"after") as Map;
            if(unknown){
                var already=Json.Get(receipt,"already_ids") as IList;
                Check(already!=null,"回执没有记录导入前已在目录中的照片，无法区分，未执行。请在 Lightroom 中手动处理。");
                var old=already.Cast<object>().Select(Id).ToList();
                ids=ResolveImported(lr,files,catalog).Values.Where(id=>!old.Contains(id)).ToList();
            }
            if(ids.Count>0&&!force&&after==null){
                var edited=MaybeEdited(lr,plan,ids,catalog);
                Check(edited.Count==0,"导入后的状态没有记录，"+ids.Count+" 张中有 "+edited.Count+" 张不能确认未被编辑，未执行: "+
                    String.Join("；",edited.GroupBy(kv=>kv.Value).Select(g=>g.Key+" "+String.Join(",",g.Take(20).Select(kv=>kv.Key))))+
                    "。请在 Lightroom 中核对，确认可以丢弃后由你本人在终端加 --force。");
            } else if(ids.Count>0&&!force){
                var now=Capture(lr,"import",ids,catalog);
                var drift=ids.Where(id=>!Equals(Json.Get(after,id),now[id].Print)).ToList();
                Check(drift.Count==0,"导入后这些照片已被调整，移除会丢失这些调整，未执行: "+String.Join(",",drift.Take(20))+"。先回滚之后的计划，或由你本人在终端加 --force。");
            }
            Approval.ClaimRollback(path,"{\"status\":\"running\"}");
            var result=new Map{{"status","rolled-back"},{"started",DateTime.UtcNow.ToString("o")},{"removed_ids",ids}};
            if(unknown)result["found_by_path"]=true;
            int code=0;
            try{
                for(int i=0;i<ids.Count;i+=100){
                    var r=lr.Call("remove_photos_from_catalog",new Map{{"photo_ids",ids.Skip(i).Take(100).ToList()},{"confirm",true}},catalog,
                        PhotoSeconds(Math.Min(100,ids.Count-i),seconds,timed));
                    if(!true.Equals(Json.Get(r,"success"))||Cli.NonEmpty(Json.Get(r,"failed")))throw new IOException("Lightroom 报告未完成: "+Json.Encode(r));
                }
                var left=ResolveImported(lr,files,catalog).Values.Where(ids.Contains).ToList();
                result["verified"]=left.Count==0;
                result["still_in_catalog"]=left;
                if(left.Count>0){result["status"]="unverified";code=3;}
                string made=Json.Get(receipt,"created_collection") as string;
                if(made!=null&&code==0){
                    // Delete only the collection this plan created, and only once nothing else is in it. Planned photos that
                    // were already in the catalog (already_ids) were put there by this import, so they do not keep it.
                    var known=((IList)(Json.Get(receipt,"already_ids")??new List<object>())).Cast<object>().Select(Id).ToList();
                    var hits=MatchCollection(ListCollections(lr,catalog),made);
                    if(hits.Count==0)result["collection"]="already-gone";
                    else{
                        var rest=CollectionIds(lr,made,catalog).Where(id=>!known.Contains(id)).ToList();
                        if(rest.Count>0){result["collection"]="kept";result["collection_photos"]=rest.Count;}
                        else{
                            var d=lr.Call("delete_collection",new Map{{"collection_name",made}},catalog);
                            if(!true.Equals(Json.Get(d,"success")))throw new IOException("收藏夹未删除: "+Json.Encode(d));
                            bool gone=MatchCollection(ListCollections(lr,catalog),made).Count==0;
                            result["collection"]=gone?"deleted":"not-deleted";
                            if(!gone){result["status"]="unverified";result["verified"]=false;code=3;}
                        }
                    }
                }
            }catch(Exception e){result["status"]="failed";result["error"]=e.Message;code=3;}
            result["finished"]=DateTime.UtcNow.ToString("o");
            Approval.WriteRollback(path,Json.Encode(result));
            result["plan"]=path;result["success"]=code==0;
            Console.WriteLine(Json.Encode(result));
            return code;
        }
    }
}
