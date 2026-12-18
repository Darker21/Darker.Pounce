"""Calls the app in each container, then looks at what arrived."""
import json, subprocess, time, urllib.request, urllib.parse, base64
def post(port):
    e={"version":"2.0","routeKey":"$default","rawPath":"/check","rawQueryString":"","headers":{"host":"x"},"isBase64Encoded":False,
       "requestContext":{"http":{"method":"GET","path":"/check","sourceIp":"127.0.0.1"},"requestId":"1","stage":"$default"}}
    r=urllib.request.Request(f"http://127.0.0.1:{port}/2015-03-31/functions/function/invocations",json.dumps(e).encode())
    t=time.time(); b=json.loads(urllib.request.urlopen(r,timeout=40).read()); return t,time.time(),b
def received():
    out=subprocess.run(["docker","compose","logs","receiver","--no-log-prefix"],capture_output=True,text=True).stdout
    return [json.loads(l) for l in out.splitlines() if l.startswith("{")]
for name,port in (("lambda",9001),("lambda-no-flush",9002)):
    before=len(received()); times=[]
    for _ in range(6):
        start,end,body=post(port); times.append(round((end-start)*1000))
    at_answer=len(received())-before
    print(name,"status",body.get("statusCode"),"ms per request",times,"| sent by the last answer:",at_answer)
    if name=="lambda":
        for k,v in received()[-1].items(): print("   ",k,v)
home=[]
for _ in range(6):
    t=time.time(); trace=json.loads(urllib.request.urlopen("http://127.0.0.1:9003/check",timeout=40).read())["traceId"]; home.append(round((time.time()-t)*1000))
print("home ms per request",home,"trace",trace); time.sleep(9)
auth={"Authorization":"Basic "+base64.b64encode(b"admin:admin").decode()}
def graf(path): return urllib.request.urlopen(urllib.request.Request("http://127.0.0.1:3000"+path,headers=auth),timeout=20).read().decode()
t=graf(f"/api/datasources/proxy/uid/tempo/api/traces/{trace}"); d=json.loads(t)
for b in d.get("batches",[]):
    for s in b["scopeSpans"]:
        for x in s["spans"]: print("   span:",x["name"],"|",{a["key"]:list(a["value"].values())[0] for a in x.get("attributes",[]) if a["key"] in("url.full","db.query.text","pounce.source")})
print("secret key in trace:","SECRET-KEY" in t,"| SQL value in trace:","SECRET-OWNER" in t)
now=int(time.time()); q=urllib.parse.urlencode({"query":'{service_name="pounce-api"}',"start":(now-300)*10**9,"end":now*10**9,"limit":500})
l=graf("/api/datasources/proxy/uid/loki/loki/api/v1/query_range?"+q)
print("logs linked to this trace:",trace in l,"| secret key in logs:","SECRET-KEY" in l)
p=json.loads(graf("/api/datasources/proxy/uid/prometheus/api/v1/query?"+urllib.parse.urlencode({"query":"sum(http_server_request_duration_seconds_count)"})))
print("request count metric:",p["data"]["result"])
