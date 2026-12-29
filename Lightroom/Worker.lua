-- Private local mailbox. One worker per Lightroom launch. No socket listener.
-- Protocol 2: optional catalog guard and in-plugin step batches.
local LrDate=import "LrDate"
local root=LrPathUtils.child(LrPathUtils.child(LrPathUtils.getStandardFilePath("home"),".config"),"lrccli")
local PROTOCOL=2
-- Measured on LrC 15.2: sleep(0.04) claimed requests after ~77 ms, sleep(0.01) after ~30 ms.
-- A LrTasks.yield() busy loop was slower (~60 ms) and also slowed the handlers, so it is not used.
local POLL_SLEEP=0.01
local function path(name) return LrPathUtils.child(root,name) end
-- Plain Lua file calls do not give up the task's time slice the way LrFileUtils calls can.
local function rename(a,b)
    if os.rename then return os.rename(a,b) end
    return LrFileUtils.move(a,b)
end
local function remove(p)
    if os.remove then return os.remove(p) end
    return LrFileUtils.delete(p)
end
local function write(name,s)
    local f=assert(io.open(path(name),"wb"))
    f:write(s.."\n")
    f:close()
end
local function read(name)
    local f=io.open(path(name),"rb")
    if not f then return nil end
    local s=f:read("*a")
    f:close()
    return s
end
local session=LrUUID.generateUUID()
_G.lrcliSession=session
-- Develop preset list cache. Listing walks every preset (~1.9 s for 1500 presets) whatever the filter,
-- so the full list is read once and filtered here with the same rules as listDevelopPresets.
-- Kept PRESET_CACHE_SECONDS; params.refresh=true reads again; creating a preset through the plugin clears it.
local LrStringUtils=import "LrStringUtils"
local PRESET_CACHE_SECONDS=60
local presetCache
local listPresets=DISPATCH.list_develop_presets
local createPreset=DISPATCH.create_develop_preset
DISPATCH.list_develop_presets=function(args)
    -- Bad argument types: let the original handler raise its own error.
    if args.query~=nil and type(args.query)~="string" or args.folder~=nil and type(args.folder)~="string" then
        return listPresets(args)
    end
    local now=LrDate.currentTime()
    local cached=presetCache~=nil and args.refresh~=true and now-presetCache.at<PRESET_CACHE_SECONDS
    if not cached then
        local all=listPresets({limit=1000000,offset=0})
        presetCache={at=now,entries=all.presets or {}}
    end
    local limit=math.max(0,math.floor(tonumber(args.limit) or 100))
    local offset=math.max(0,math.floor(tonumber(args.offset) or 0))
    local query=args.query and LrStringUtils.lower(args.query)
    local out,count={},0
    for _,entry in ipairs(presetCache.entries) do
        if (not args.folder or entry.folder==args.folder)
            and (not query or LrStringUtils.lower(entry.name or ""):find(query,1,true)) then
            count=count+1
            if count>offset and #out<limit then
                out[#out+1]={name=entry.name,folder=entry.folder,scope=entry.scope,uuid=entry.uuid}
            end
        end
    end
    return {success=true,presets=out,count=count,has_more=offset+#out<count,
        cached=cached,cache_age_seconds=math.floor(now-presetCache.at)}
end
if createPreset then
    DISPATCH.create_develop_preset=function(args)
        presetCache=nil
        local result=createPreset(args)
        presetCache=nil
        return result
    end
end
-- Refuse to run anything if the open catalog is not the one the client checked.
local function guard(req)
    if req.catalog==nil then return end
    if DISPATCH.get_catalog_info({}).path~=req.catalog then error("Catalog changed",0) end
end
-- Steps run in order inside one request. Stops at the first error unless keep_going.
-- budget (seconds) stops starting new steps; unrun steps are simply absent from results.
local function batch(req)
    local steps=req.steps
    assert(type(steps)=="table" and #steps>=1 and #steps<=1000,"steps must hold 1 to 1000 items")
    local stop=type(req.budget)=="number" and LrDate.currentTime()+req.budget or nil
    local out={}
    for i,step in ipairs(steps) do
        if stop and LrDate.currentTime()>=stop then break end
        local handler=type(step)=="table" and DISPATCH[step.action]
        local ok,data
        if handler then
            ok,data=LrTasks.pcall(function() return handler(step.params or {}) end)
        else
            ok,data=false,"Unsupported action"
        end
        out[i]=ok and {result=data} or {error=tostring(data)}
        if not ok and req.keep_going~=true then break end
    end
    return {results=out,count=#out}
end
local function serve()
    local raw=read("request")
    if not raw then return end
    -- Polled every 10 ms: ignore half-written, foreign or malformed files quietly instead of logging each time.
    local decoded,req=pcall(function() return JSON:decode(raw) end)
    if not decoded or type(req)~="table" or type(req.id)~="string" or not req.id:match("^%x+$") or req.session~=session then return end
    local claimed=req.id..".running"
    if not rename(path("request"),path(claimed)) then return end
    local ok,data=LrTasks.pcall(function()
        assert(os.time()<=req.expires,"Expired request")
        guard(req)
        if req.action=="lrccli.batch" then return batch(req) end
        local handler=assert(DISPATCH[req.action],"Unsupported action")
        return handler(req.params or {})
    end)
    local result={id=req.id}
    if ok then result.result=data else result.error=tostring(data) end
    local encoded,payload=pcall(function() return JSON:encode(result) end)
    if not encoded then payload=JSON:encode({id=req.id,error="Cannot encode result"}) end
    write(req.id..".result",payload)
    remove(path(claimed))
    return true
end
LrFunctionContext.postAsyncTaskWithContext("LRCCliWorker",function()
    LrFileUtils.createAllDirectories(root)
    write("session",session)
    write("worker.json",JSON:encode({session=session,protocol=PROTOCOL}))
    Log.info("LRCCli ready")
    local checked=LrDate.currentTime()
    while _G.lrcliSession==session do
        -- serve() returns at once when there is no request file.
        local ok,err=LrTasks.pcall(serve)
        if not ok then Log.error(tostring(err)) end
        local now=LrDate.currentTime()
        -- A reloaded plugin starts a new worker that rewrites the session file; the old one quits.
        if now-checked>2 then
            checked=now
            local s=read("session")
            if s and s:match("^%s*(%S+)")~=session then break end
        end
        LrTasks.sleep(POLL_SLEEP)
    end
    Log.info("LRCCli worker stopped")
end)
