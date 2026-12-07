async ({ action, argument, site, episode, original, next }) => {
  const clean = value => (value || '').normalize('NFKC').replace(/[\s《》\u200b-\u200d\ufeff]+/g, '').toLowerCase();
  const originalLabel = /原版|原[声音](?!带)|\boriginal\b/i;
  const dubbedLabel = /中文版|中文配音|国语|普通话|配音版|mandarin|dubbed/i;
  const extraLabel = /预告|花絮|幕后|片段|解说|混剪|原声带|\bOST\b|trailer/i;
  const editionSuffix = /\s*[\[(（【]?\s*(?:原版|原[声音]版?|original)\s*[)）】\]]?\s*$/i;
  const episodeNumber = value => Number(String(value ?? '').match(/^\s*(?:第\s*)?(\d{1,6})(?:(?:\s*[集话期])|(?=\s*$))/)?.[1]) || null;
  const getUrl = raw => {
    try { return new URL(raw, location.href); } catch { return null; }
  };
  const visible = element => element?.getClientRects().length && element.checkVisibility();
  const videos = [...document.querySelectorAll('video')].filter(video => visible(video) && video.videoWidth);
  const area = element => element.clientWidth * element.clientHeight;
  const longProgramme = site === 'tencent' && location.pathname.startsWith('/x/cover/');
  const advert = site === 'tencent' && [...document.querySelectorAll('[class*="ad_count"], [class*="ad-count"], [class*="ad_skip"], [class*="pause_ad"]')].some(visible);
  const video = videos.sort((a, b) => {
    if (longProgramme && (a.duration > 90) !== (b.duration > 90)) return Number(b.duration > 90) - Number(a.duration > 90);
    return area(b) - area(a);
  })[0];

  if (action === 'select') {
    const wanted = clean(argument);
    if (!wanted) return 'unmatched';
    function score(name) {
      const title = clean(name);
      if (title === wanted) return 1000;
      if (title.startsWith(wanted)) return 800 - Math.min(title.length - wanted.length, 90);
      if (title.includes(wanted)) return 650 - Math.min(title.length - wanted.length, 90);
      const tokens = argument.normalize('NFKC').toLowerCase().match(/[a-z\d]+|[\u3400-\u9fff]+/g) || [];
      if (tokens.length > 1 && tokens.every(token => title.includes(token))) return 490 - Math.min(title.length, 80);
      if (wanted.length < 4 || !/[\u3400-\u9fff]/.test(wanted)) return 0;
      const pairs = [...new Set(Array.from({ length: wanted.length - 1 }, (_, index) => wanted.slice(index, index + 2)))];
      const coverage = pairs.filter(pair => title.includes(pair)).length / pairs.length;
      return coverage >= .7 ? Math.round(350 * coverage) : 0;
    }
    const entries = [...document.querySelectorAll('a[href]')].flatMap(anchor => {
      const address = getUrl(anchor.href);
      const valid = address?.protocol === 'https:' && !address.port && !address.username && !address.password && (site === 'bili'
        ? /(^|\.)bilibili\.com$/.test(address.hostname) && /^\/(video|bangumi\/play)\//.test(address.pathname)
        : address.hostname === 'v.qq.com' && /^\/x\/(cover|page)\//.test(address.pathname));
      if (!valid || !visible(anchor)) return [];
      const names = [anchor.title, anchor.textContent, ...[...anchor.querySelectorAll('[title]')].map(e => e.title)];
      const explicitOriginal = names.some(name => name && editionSuffix.test(name) && !dubbedLabel.test(name) &&
        !extraLabel.test(name) && clean(name.replace(editionSuffix, '')) === wanted);
      if (original && names.some(name => dubbedLabel.test(name)) && !explicitOriginal) return [];
      const rank = Math.max(0, ...names.map(score));
      const programme = site === 'bili' ? address.pathname.startsWith('/bangumi/play/') : address.pathname.startsWith('/x/cover/');
      if ((episode || original) && !programme && !explicitOriginal) return [];
      if (original && names.some(name => extraLabel.test(name)) && !explicitOriginal) return [];
      const url = new URL(address.origin + address.pathname);
      if (site === 'bili') {
        const part = address.searchParams.get('p');
        if (/^\d+$/.test(part)) url.searchParams.set('p', part);
        if (address.searchParams.get('theme') === 'movie') url.searchParams.set('theme', 'movie');
      }
      return rank ? [{ url: url.href, rank, programme, explicitOriginal }] : [];
    });
    if (site === 'tencent' && location.pathname.startsWith('/x/search/')) {
      for (const card of document.querySelectorAll('.pc-summary')) {
        const title = card.querySelector('.pc-summary__title')?.textContent;
        const play = card.querySelector('.pc-summary__buttons .play-button[dt-eid="play_bar"]');
        const rank = score(title);
        if (!rank || !visible(play) || !/^(立即|继续)?播放$/.test(clean(play.textContent))) continue;
        // The card's synopsis can say "英语" even when the play button opens the Mandarin edition.
        const cid = new URLSearchParams(play.getAttribute('dt-params') || '').get('cid');
        if (!/^[\w-]+$/.test(cid ?? '')) continue;
        entries.push({ url: 'https://v.qq.com/x/cover/' + cid + '.html', rank, programme: true, explicitOriginal: false });
      }
    }
    if (!entries.length) return 'unmatched';
    entries.sort((a, b) =>
      (original ? Number(b.explicitOriginal) - Number(a.explicitOriginal) : 0) ||
      Number(b.programme) - Number(a.programme) || b.rank - a.rank);
    setTimeout(() => location.assign(entries[0].url), 100);
    return original && entries[0].explicitOriginal ? 'selected-original' : 'selected';
  }

  if (action === 'media-choice') {
    const pageUrl = new URL(location.href);
    const choose = (entries, current) => {
      const selected = entries.find(entry => entry.id === current);
      if (next) {
        if (!selected?.number) return null;
        const later = entries.slice(entries.indexOf(selected) + 1)
          .filter(entry => entry.group === selected.group && entry.number > selected.number && !(selected.original && entry.dubbed));
        if (!later.length) return null;
        return (selected.original && later.find(entry => entry.number === later[0].number && entry.original)) || later[0];
      }
      if (episode || original) {
        const matching = entries.filter(entry => (!episode || entry.number === episode) && (!original || entry.original));
        return matching.find(entry => entry.id === current) ?? matching[0] ?? null;
      }
      return selected ?? null;
    };
    const biliEpisode = location.pathname.match(/^\/bangumi\/play\/(ep|ss)(\d+)\/?$/);
    if (site === 'bili' && biliEpisode) {
      const [, type, id] = biliEpisode;
      const initial = globalThis.__INITIAL_STATE__?.epList;
      let main = Array.isArray(initial) ? initial : [];
      let extras = [];
      try {
        const query = type === 'ep' ? 'ep_id=' : 'season_id=';
        const response = await fetch('https://api.bilibili.com/pgc/view/web/season?' + query + id, {
          credentials: 'include', signal: AbortSignal.timeout(3000)
        });
        if (response.ok) {
          const result = (await response.json()).result;
          if (Array.isArray(result?.episodes)) main = result.episodes;
          if (original && Array.isArray(result?.section)) extras = result.section
            .filter(section => originalLabel.test(section.title) && Array.isArray(section.episodes))
            .flatMap((section, index) => section.episodes.map(item => ({ ...item, originalSection: index + 1 })));
        }
      } catch { /* Use playback-page metadata when the catalogue is unavailable. */ }
      const entries = [...main, ...extras].flatMap(item => {
        const itemId = String(item.id ?? item.ep_id ?? '');
        if (!/^\d+$/.test(itemId) || item.is_view_hide) return [];
        const number = episodeNumber(item.title) ?? episodeNumber(item.show_title);
        const labels = [item.title, item.show_title, item.long_title].filter(Boolean).join(' ');
        if (extraLabel.test(labels)) return [];
        const isOriginal = (item.originalSection || originalLabel.test(labels)) && !dubbedLabel.test(labels) && !extraLabel.test(labels);
        const url = new URL('https://www.bilibili.com/bangumi/play/ep' + itemId);
        if (pageUrl.searchParams.get('theme') === 'movie') url.searchParams.set('theme', 'movie');
        return [{ id: itemId, number, url: url.href, original: isOriginal, dubbed: dubbedLabel.test(labels),
          group: item.originalSection ?? 0, label: number ? '第 ' + number + ' 集' : '' }];
      });
      return choose(entries, type === 'ep' ? id : '');
    }
    if (site === 'bili' && /^\/video\/BV[\w]+\/?$/.test(location.pathname)) {
      const pages = globalThis.__INITIAL_STATE__?.videoData?.pages;
      const current = Number(pageUrl.searchParams.get('p')) || 1;
      const entries = (Array.isArray(pages) ? pages : []).map(page => {
        const url = new URL(location.href);
        url.searchParams.set('p', page.page);
        return { id: page.page, number: page.page, url: url.href, label: '第 ' + page.page + ' 集',
          original: originalLabel.test(page.part) && !dubbedLabel.test(page.part) && !extraLabel.test(page.part) };
      });
      return choose(entries, current);
    }
    const tencentCover = location.pathname.match(/^\/x\/cover\/([\w-]+)(?:\/([\w-]+)\.html)?\/?$/);
    if (site === 'tencent' && tencentCover) {
      const [, cover, current] = tencentCover;
      const prefix = '/x/cover/' + cover + '/';
      const entries = new Map();
      const add = (id, label, number) => {
        if (!/^[\w-]+$/.test(id ?? '') || extraLabel.test(label)) return;
        const isOriginal = originalLabel.test(label) && !dubbedLabel.test(label);
        if (!number && !isOriginal) return;
        entries.set(id, { id, number, original: isOriginal, dubbed: dubbedLabel.test(label), label: number ? '第 ' + number + ' 集' : '',
          url: 'https://v.qq.com' + prefix + id + '.html' });
      };
      const groups = globalThis.__pinia?.episodeMain?.listData;
      for (const item of Object.values(groups ?? {}).flat().map(entry => entry?.item_params).filter(Boolean)) {
        if (String(item.is_trailer) === '1') continue;
        const label = [item.title, item.subtitle, item.language].filter(Boolean).join(' ');
        add(item.vid, label, episodeNumber(item.episode_number) ?? episodeNumber(item.title));
      }
      for (const item of document.querySelectorAll('.video-list__container .video-item[dt-params]')) {
        const params = new URLSearchParams(item.getAttribute('dt-params') || '');
        if (params.get('cid') !== cover) continue;
        const title = item.querySelector('.video-item-right-main[title]')?.getAttribute('title') || '';
        add(params.get('vid'), title, episodeNumber(title));
      }
      for (const item of document.querySelectorAll('.episode-item-rect[data-vid], .episode-item-rect--number[data-vid], .episode-list-rect a[href], a[href*="/x/cover/"]')) {
        const address = item.href ? getUrl(item.href) : null;
        if (address && (address.origin !== 'https://v.qq.com' || !address.pathname.startsWith(prefix))) continue;
        const id = item.dataset?.vid ?? address?.pathname.slice(prefix.length).match(/^([\w-]+)\.html$/)?.[1];
        const label = item.title || item.dataset?.title || item.textContent || '';
        const previous = entries.get(id);
        add(id, label, episodeNumber(label) ?? previous?.number);
        if (previous?.original && !dubbedLabel.test(label)) entries.get(id).original = true;
      }
      const ordered = [...entries.values()].sort((a, b) => (a.number ?? Infinity) - (b.number ?? Infinity));
      return choose(ordered, current);
    }
    return null;
  }

  if (action === 'original-audio') {
    const tracks = Array.from(video?.audioTracks ?? []);
    const desired = tracks.find(track => originalLabel.test(track.label) && !dubbedLabel.test(track.label) &&
      !extraLabel.test(track.label));
    if (!desired) return false;
    for (const track of tracks) track.enabled = track === desired;
    return desired.enabled;
  }

  if (action === 'dubbed-edition') {
    return dubbedLabel.test(document.title);
  }

  if (action === 'state') {
    const fullscreen = document.fullscreenElement;
    const bounds = fullscreen?.getBoundingClientRect();
    return {
      ad: advert || (longProgramme && !!video && !(video.duration > 90)),
      playing: !!video && !video.paused && !video.ended && video.readyState >= 2 && video.currentTime > 0,
      ended: document.documentElement.hasAttribute('data-oopz-ended') || (!!video?.ended && !advert),
      time: video?.currentTime || 0,
      muted: !!video?.muted,
      volume: video?.volume || 0,
      height: video?.videoHeight || 0,
      fills: !!video && !!fullscreen && (fullscreen === video || fullscreen.contains(video)) &&
        !!bounds && Math.abs(bounds.left) <= 2 && Math.abs(bounds.top) <= 2 &&
        Math.abs(bounds.right - innerWidth) <= 2 && Math.abs(bounds.bottom - innerHeight) <= 2
    };
  }

  if (action === 'play') {
    const button = document.querySelector(site === 'bili' ? '.bpx-player-ctrl-play, .bpx-player-overlay' : '.txp_btn_play');
    if (visible(button)) { button.click(); return; }
    if (video?.paused && !advert) await video.play().catch(() => {});
    return;
  }
  if (action === 'pause' || action === 'resume') {
    if (!video || advert || video.ended) return false;
    if (action === 'pause') video.pause();
    else if (video.paused) await video.play().catch(() => {});
    return video.paused === (action === 'pause');
  }
  if (!video) return;

  if (action === 'arm-end') {
    document.documentElement.removeAttribute('data-oopz-ended');
    video.addEventListener('ended', () => document.documentElement.setAttribute('data-oopz-ended', ''), { once: true });
  }

  const qualityControl = () => {
    const selector = site === 'bili' ? '.bpx-player-ctrl-quality' : '.txp_btn_definition, .txp_btn_quality';
    const known = document.querySelector(selector);
    if (visible(known)) return known;
    const frame = video.getBoundingClientRect();
    return [...document.querySelectorAll('button, [role="button"], [class*="definition"], [class*="quality"]')].find(candidate => {
      const rect = candidate.getBoundingClientRect();
      return visible(candidate) && rect.bottom >= frame.bottom - 105 && /^(?:4k|\d{3,4}p)$/i.test(candidate.textContent.trim());
    });
  };

  if (action === 'quality-anchor') {
    const control = qualityControl();
    if (!control) return null;
    const bounds = control.getBoundingClientRect();
    return { x: bounds.left + bounds.width / 2, y: bounds.top + bounds.height / 2 };
  }

  if (action === 'sound' && (video.muted || video.volume === 0)) {
    const button = document.querySelector(site === 'bili' ? '.bpx-player-ctrl-volume' : '.txp_btn_volume');
    if (visible(button)) button.click();
    video.muted = false;
    if (video.volume === 0) video.volume = .8;
  }

  if (action === 'quality' || action === 'quality-auto') {
    const control = qualityControl();
    if (!control) return { target: 0, available: [] };
    const menuItems = () => [...document.querySelectorAll('.bpx-player-ctrl-quality-menu-item, [class*="definition"][class*="item"], .txp_menu_item, [role="menuitem"]')]
      .filter(visible).map(item => ({ item, label: item.textContent.trim(), height: Number(item.textContent.match(/(1080|720|540|480|360|270)\s*p/i)?.[1]) }))
      .filter(entry => !entry.item.matches('[disabled], [aria-disabled="true"]'));
    let levels = menuItems();
    if (!levels.length) {
      control.click();
      await new Promise(resolve => setTimeout(resolve, 250));
      levels = menuItems();
    }
    const automatic = levels.find(level => /自动/.test(level.label));
    const locked1080 = levels.some(level => level.height === 1080 && /登录|开通|购买|解锁/.test(level.label));
    levels = levels.filter(level => level.height > 0 && !/自动|登录|开通|购买|解锁|VIP|会员|高码率|HDR|杜比/i.test(level.label));
    if (action === 'quality-auto' || locked1080 && !levels.some(level => level.height === 1080)) {
      automatic?.item.click();
      return { target: 0, available: levels.map(level => level.height) };
    }
    const preferred = levels.find(level => level.height === 1080) ?? levels.filter(level => level.height < 1080).sort((a, b) => b.height - a.height)[0];
    if (preferred && preferred.height !== video.videoHeight) preferred.item.click();
    if (!preferred) automatic?.item.click();
    return { target: preferred?.height || 0, available: [...new Set(levels.map(level => level.height))] };
  }

  if (action === 'fill' || action === 'fullscreen') {
    if (document.fullscreenElement === video || document.fullscreenElement?.contains(video)) return;
    if (action === 'fill') {
      const button = document.querySelector(site === 'bili' ? '.bpx-player-ctrl-full' : '.txp_btn_fullscreen');
      if (visible(button)) { button.click(); return; }
    }
    const host = site === 'bili' ? video.closest('.bpx-player-container, #bilibili-player') : video.closest('#player-container, .txp_player');
    await (host || video).requestFullscreen();
  }
}
