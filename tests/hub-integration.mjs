// Run with Node 24 after dotnet build -c Release. Uses only a disposable loopback server.
import { spawn } from 'node:child_process'
import { once } from 'node:events'
import { readFileSync, mkdtempSync, rmSync } from 'node:fs'
import { randomUUID } from 'node:crypto'
import { createInterface } from 'node:readline'
import { resolve } from 'node:path'
import { tmpdir } from 'node:os'
import assert from 'node:assert/strict'
const dir = mkdtempSync(resolve(tmpdir(), 'assistant-hub-'))
const password = randomUUID()
const child = spawn(process.execPath, ['launcher.mjs'], {
  cwd: resolve(process.argv[2]), stdio: ['ignore','pipe','inherit'],
  env: {...process.env, HOST:'127.0.0.1', PORT:'0', HUB_DATA:dir, HUB_PASSWORD:password, HUB_SECURE:'0'}
})
const timer = setTimeout(() => child.kill(), 45000)
let app
try {
  const [line] = await once(createInterface({input:child.stdout}),'line')
  const base = line.split(' ').at(-1)
  assert.equal(new URL(base).hostname, '127.0.0.1')
  let cookie=''
  async function post(path,body){
    const r=await fetch(base+path,{method:'POST',headers:{'x-hub':'1',cookie},
      body:typeof body==='string'?body:JSON.stringify(body)})
    assert.ok(r.ok, path+' '+r.status)
    if(r.headers.has('set-cookie'))cookie=r.headers.get('set-cookie').split(';')[0]
    await r.text()
  }
  const spec=JSON.parse(readFileSync('hub.json'))
  const patch=readFileSync('workflows/official.json','utf8')
  const {version,build}=JSON.parse(patch)
  await post('/api/login',{password})
  await post('/api/projects',spec)
  const route='/api/admin/'+spec.id+'/'
  const incomplete=spawn('dotnet',['tests/bin/Release/net10.0/Tests.dll','--hub',base])
  app=incomplete
  const failed=once(incomplete,'exit')
  let error=''
  incomplete.stderr.on('data',chunk=>{error+=chunk})
  assert.equal((await createInterface({input:incomplete.stdout})[Symbol.asyncIterator]().next()).value,'Subscribed')
  await post(route+'news',{title:'只发公告',content:'没有文件'})
  assert.equal((await failed)[0],1)
  assert.match(error,/软件、工作流/)
  console.log('PASS: news without downloads fails the integration check')
  app=spawn('dotnet',['tests/bin/Release/net10.0/Tests.dll','--hub',base],{stdio:['ignore','pipe','inherit']})
  const results = createInterface({input:app.stdout})[Symbol.asyncIterator]()
  const exit = once(app,'exit')
  assert.equal((await results.next()).value,'Subscribed')
  await post(route+'news',{title:'测试公告',content:'独立更新'})
  await post(route+'release?filename=AIWorkAssistant-v0.3.1-Setup-x64.exe&channel=stable&version=0.3.1&build=3001','fixture')
  await post(route+'patch?filename=official.json&channel=stable&version='+version+'&build='+build,patch)
  assert.equal((await results.next()).value,'Hub OK')
  assert.equal((await exit)[0],0)
  console.log('PASS: install project, SSE, news, independent channels, workflow parsing, file hashes')
} finally {
  clearTimeout(timer)
  app?.kill()
  if(child.exitCode===null && !child.signalCode){child.kill(); await once(child,'exit')}
  rmSync(dir,{recursive:true,force:true})
}
