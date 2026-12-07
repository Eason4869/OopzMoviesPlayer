import { readFile } from 'node:fs/promises';
import vm from 'node:vm';
import assert from 'node:assert/strict';
const source=await readFile(new URL('../automation/player.js',import.meta.url),'utf8');
async function select(entries, query='三体', original=false) {
  let destination;
  const anchors=entries.map(([href,title])=>({href,title,textContent:title,querySelectorAll:()=>[],getClientRects:()=>[1],checkVisibility:()=>true}));
  const document={querySelectorAll:selector=>selector==='a[href]'?anchors:[]};
  const location={href:'https://search.bilibili.com/all?keyword=test',pathname:'/all',assign:url=>{destination=url;}};
  const run=vm.runInNewContext(`(${source})`,{document,location,URL,setTimeout:fn=>fn()});
  await run({action:'select',argument:query,site:'bili',original});
  return destination;
}
assert.equal(await select([['https://www.bilibili.com/video/BV1111111111','三体'],['https://www.bilibili.com/bangumi/play/ss123','三体 动画']]),'https://www.bilibili.com/bangumi/play/ss123','relevant official programme wins over exact UGC title');
assert.equal(await select([['https://www.bilibili.com/bangumi/play/ss123','无关作品'],['https://www.bilibili.com/video/BV1111111111','三体']]),'https://www.bilibili.com/video/BV1111111111','unrelated official result must not suppress matching UGC');
assert.equal(await select([['https://evil.example/bangumi/play/ss123','三体']]),undefined,'foreign programme URL rejected');
assert.equal(await select([
  ['https://www.bilibili.com/bangumi/play/ep123','蜘蛛侠：英雄远征（中文版）'],
  ['https://www.bilibili.com/bangumi/play/ep456','蜘蛛侠：英雄远征（原版）']
], '蜘蛛侠：英雄远征', true), 'https://www.bilibili.com/bangumi/play/ep456','explicit original edition wins over the dubbed edition');
assert.equal(await select([
  ['https://www.bilibili.com/bangumi/play/ep123','蜘蛛侠：英雄远征（中文版）']
], '蜘蛛侠：英雄远征', true), undefined,'known dubbed search results cannot fulfill an original request');
assert.equal(await select([
  ['https://www.bilibili.com/bangumi/play/ep123','武林第一季之后传 原版'],
  ['https://www.bilibili.com/bangumi/play/ep456','武林第一季']
], '武林第一季', true), 'https://www.bilibili.com/bangumi/play/ep456','a similarly named original cannot override an exact programme match');
const tencentCardPlay = {
  textContent: '立即播放', getClientRects: () => [1], checkVisibility: () => true,
  getAttribute: () => 'cid=96sxjj429lictza&language=mandarin'
};
const card = {
  querySelector: selector => selector === '.pc-summary__title' ?
    { textContent: '蜘蛛侠：英雄远征\u200b' } : tencentCardPlay
};
let tencentDestination;
const tencent = vm.runInNewContext('(' + source + ')', {
  document: { querySelectorAll: selector => selector === '.pc-summary' ? [card] : [] },
  location: { href: 'https://v.qq.com/x/search/?q=蜘蛛侠', pathname: '/x/search/',
    assign: url => { tencentDestination = url; } },
  URL, URLSearchParams, setTimeout: fn => fn()
});
assert.equal(await tencent({ action: 'select', argument: '蜘蛛侠：英雄远征', site: 'tencent', original: true }), 'selected',
  'a Mandarin play button opens the work for version lookup and cannot verify original');
assert.equal(tencentDestination, 'https://v.qq.com/x/cover/96sxjj429lictza.html');
console.log('PASS official programme priority, related UGC fallback, source allowlist');
