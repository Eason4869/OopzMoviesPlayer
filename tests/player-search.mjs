import { readFile } from 'node:fs/promises';
import vm from 'node:vm';
import assert from 'node:assert/strict';
const source=await readFile(new URL('../automation/player.js',import.meta.url),'utf8');
async function select(entries, query='三体') {
  let destination;
  const anchors=entries.map(([href,title])=>({href,title,textContent:title,querySelectorAll:()=>[],getClientRects:()=>[1],checkVisibility:()=>true}));
  const document={querySelectorAll:selector=>selector==='a[href]'?anchors:[]};
  const location={href:'https://search.bilibili.com/all?keyword=test',pathname:'/all',assign:url=>{destination=url;}};
  const run=vm.runInNewContext(`(${source})`,{document,location,URL,setTimeout:fn=>fn()});
  await run({action:'select',argument:query,site:'bili'});
  return destination;
}
assert.equal(await select([['https://www.bilibili.com/video/BV1111111111','三体'],['https://www.bilibili.com/bangumi/play/ss123','三体 动画']]),'https://www.bilibili.com/bangumi/play/ss123','relevant official programme wins over exact UGC title');
assert.equal(await select([['https://www.bilibili.com/bangumi/play/ss123','无关作品'],['https://www.bilibili.com/video/BV1111111111','三体']]),'https://www.bilibili.com/video/BV1111111111','unrelated official result must not suppress matching UGC');
assert.equal(await select([['https://evil.example/bangumi/play/ss123','三体']]),undefined,'foreign programme URL rejected');
console.log('PASS official programme priority, related UGC fallback, source allowlist');
