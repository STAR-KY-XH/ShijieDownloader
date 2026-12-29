const fs=require("fs"),https=require("https"),crypto=require("crypto");
const [,,url,out]=process.argv;
function go(u,out,depth){return new Promise(res=>{
  const req=https.get(u,{headers:{"User-Agent":"Mozilla/5.0"}},r=>{
    if(r.statusCode>=300&&r.statusCode<400&&r.headers.location&&depth<10){r.resume();return res(go(r.headers.location,out,depth+1));}
    if(r.statusCode!==200){r.resume();return res({ok:false,err:"HTTP "+r.statusCode});}
    const ws=fs.createWriteStream(out);let got=0;
    r.on("data",c=>{got+=c.length;});
    r.on("end",()=>ws.end(()=>res({ok:true,bytes:got})));
    r.on("error",e=>{ws.destroy();res({ok:false,err:e.message})});
    r.pipe(ws);
  });
  req.on("error",e=>res({ok:false,err:e.code||e.message}));
  req.setTimeout(120000,()=>req.destroy(new Error("timeout")));
});}
(async()=>{const r=await go(url,out,0);console.log(JSON.stringify(r));})().catch(e=>{console.log("ERR "+e.message)});