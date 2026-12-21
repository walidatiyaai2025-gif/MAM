const fs = require('node:fs');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const source = fs.readFileSync('src/MAM.Web/wwwroot/p137-bulk-folder-import.js','utf8');
const start = source.indexOf('function selectFiles(');
const end = source.indexOf('function normalizeBrowserPath(',start);
assert(start >= 0 && end > start);
for (const arabic of [false,true]) {
  let alerts=[], iterated=0;
  const stateModel={files:new Map(),rootName:'old',session:{},scan:{}};
  const ctx={stateModel,t:(en,ar)=>arabic?ar:en,document:{getElementById:()=>null},window:{alert:x=>alerts.push(x)},renderEmptyMetrics(){},setStatus(){},updateButtons(){},normalizeBrowserPath:x=>x,allowed:()=>new Set(['.jpg']),ext:()=>'.jpg'};
  vm.createContext(ctx);
  vm.runInContext(source.slice(start,end),ctx);
  for(const count of [5001,50000]){
    ctx.selectFiles({length:count,*[Symbol.iterator](){iterated++;throw Error('Oversized folder enumerated');}});
    assert.equal(stateModel.files.size,0);
    assert.equal(stateModel.session,null);
    assert.match(alerts.at(-1),arabic?/٥٠٠٠/:/5,000/);
  }
  assert.equal(iterated,0);
  ctx.selectFiles(Array.from({length:5000},(_,i)=>({name:i+'.jpg',webkitRelativePath:'folder/'+i+'.jpg'})));
  assert.equal(stateModel.files.size,5000);
  assert.equal(alerts.length,2);
}
console.log('PASS: 5000 accepted; 5001 and 50000 rejected before enumeration, AR/EN');
