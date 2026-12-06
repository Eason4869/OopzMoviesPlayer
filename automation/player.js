async ({ action, argument, site }) => {
  const clean = value => (value || '').normalize('NFKC').replace(/[\s《》]+/g, '').toLowerCase();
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
      const address = new URL(anchor.href, location.href);
      const valid = site === 'bili'
        ? /(^|\.)bilibili\.com$/.test(address.hostname) && /^\/(video|bangumi\/play)\//.test(address.pathname)
        : address.hostname === 'v.qq.com' && /^\/x\/(cover|page)\//.test(address.pathname);
      if (!valid || !visible(anchor)) return [];
      const names = [anchor.title, anchor.textContent, ...[...anchor.querySelectorAll('[title]')].map(e => e.title)];
      const rank = Math.max(0, ...names.map(score));
      const programme = site === 'bili' ? address.pathname.startsWith('/bangumi/play/') : address.pathname.startsWith('/x/cover/');
      return rank ? [{ url: address.origin + address.pathname, rank, programme }] : [];
    });
    if (!entries.length) return 'unmatched';
    entries.sort((a, b) => Number(b.programme) - Number(a.programme) || b.rank - a.rank);
    setTimeout(() => location.assign(entries[0].url), 100);
    return 'selected';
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
