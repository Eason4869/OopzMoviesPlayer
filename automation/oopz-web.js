async ({ domain, textChannel, locate, discover, replyPhase, message, replyId, baseline }) => {
  const status = (message, ok = false, commands = [], domains = []) => ({ ok, message, commands, domains });
  const compact = value => value.normalize('NFKC').replace(/\s+/g, '').trim();
  const readDomainId = value => /(?:域\s*ID|\bID)\s*[:：]?\s*(\d{6,24})(?!\d)/i.exec(value.normalize('NFKC'))?.[1];
  const nodes = () => {
    const output = [];
    const roots = [document];
    for (const root of roots) {
      for (const element of root.querySelectorAll('*')) {
        if (element.shadowRoot) roots.push(element.shadowRoot);
        if (element.matches('flt-semantics, flt-semantics-placeholder, [role="log"], [role="listitem"], [role="button"], [aria-label], textarea, input, [contenteditable="true"]')) output.push(element);
      }
    }
    return output;
  };
  const label = element => (element.getAttribute('aria-label') || element.getAttribute('placeholder') || element.getAttribute('title') || element.textContent || '').trim();
  let semantic = nodes();
  const accessibility = semantic.find(element => element.tagName.toLowerCase() === 'flt-semantics-placeholder' && /enable accessibility|启用无障碍/i.test(label(element)));
  if (accessibility && !semantic.some(element => element.tagName.toLowerCase() === 'flt-semantics')) {
    accessibility.click();
    await new Promise(resolve => setTimeout(resolve, 300));
    semantic = nodes();
  }

  const items = semantic.map(element => ({ element, text: label(element), rect: element.getBoundingClientRect() }))
    .filter(item => item.rect.width && item.rect.height && item.text.length > 0 && item.text.length < 650);
  if (items.some(item => /^(手机号登录|密码登录|验证码登录|扫码登录|请输入手机号|登录oopz)$/i.test(compact(item.text))))
    return status('请先在内置 Oopz 网页完成登录。');
  if (items.length === 0) return status('Oopz 网页尚未提供可读取的界面，正在等待加载。');

  if (discover) {
    const sidebar = items.filter(item => item.rect.left < innerWidth * .36);
    const descriptors = sidebar.flatMap(item => {
      const id = readDomainId(item.text);
      if (!id) return [];
      const separateName = sidebar.find(candidate => candidate.rect.top >= item.rect.top - 58 && candidate.rect.top < item.rect.top && !/[0-9]/.test(candidate.text));
      const inlineName = item.text.replace(/(?:域\s*ID|\bID)\s*[:：]?\s*\d{6,24}.*/i, '').trim();
      const textChannels = sidebar.flatMap(channel => channel.text === '主页' ? ['主页'] : /^(?:文字频道|文本频道)\s*[:：]\s*(.+)$/.exec(channel.text)?.[1] || []);
      const voiceChannels = sidebar.flatMap(channel => /^(?:语音频道)\s*[:：]\s*(.+)$/.exec(channel.text)?.[1] || (/^(.+?)\s+\d{1,3}\s*\/\s*\d{1,3}$/.exec(channel.text)?.[1] ?? []));
      return [{ id, name: inlineName || separateName?.text || 'Oopz 域 ' + id, textChannels: [...new Set(textChannels)], voiceChannels: [...new Set(voiceChannels)] }];
    });
    const domains = [...new Map(descriptors.map(candidate => [candidate.id, candidate])).values()];
    return domains.length ? status('已识别网页当前打开的域和频道。', true, [], domains) : status('请在已登录的 Oopz 网页打开要使用的域。');
  }

  const targetDomain = !!domain && items.some(item => readDomainId(item.text) === domain && item.rect.left < innerWidth * 0.34 && item.rect.top < innerHeight * 0.35);
  if (!targetDomain) {
    if (locate) {
      const match = items.find(item => readDomainId(item.text) === domain && /进入|前往|打开/.test(item.text));
      if (match) match.element.click();
    }
    return status('内置 Oopz 网页正在等待定位已保存的域。');
  }

  const exactChannel = items.filter(item => compact(item.text) === compact(textChannel));
  const heading = exactChannel.find(item => item.rect.left >= innerWidth * 0.18 && item.rect.top < innerHeight * 0.36 && item.element.getAttribute('role') !== 'listitem');
  if (!heading) {
    if (locate) exactChannel.find(item => item.rect.left < innerWidth * 0.35)?.element.click();
    return status('内置 Oopz 网页正在定位保存的文字频道。');
  }

  const editorSelector = 'textarea, input:not([type]), input[type="text"], [contenteditable="true"]';
  const activeEditor = () => {
    let active = document.activeElement;
    while (active?.shadowRoot?.activeElement) active = active.shadowRoot.activeElement;
    return active?.matches(editorSelector) ? active : null;
  };
  const channelKey = compact(textChannel);
  const composer = items.find(item => item.rect.left >= innerWidth * 0.17 && item.rect.top >= innerHeight * 0.65 &&
    compact(item.text).replace(/^发送(?:至|到)频道[:#]?/, '') === channelKey && /^发送(?:至|到)频道/.test(compact(item.text)));
  const editor = activeEditor();
  const editorTop = editor?.getBoundingClientRect().top;
  const chatBottom = composer?.rect.top ?? (editorTop >= innerHeight * 0.65 ? editorTop : innerHeight * .92);
  const chatItems = items.filter(item => item.rect.left >= innerWidth * 0.16 && item.rect.top >= heading.rect.bottom && item.rect.top < chatBottom &&
    !item.element.closest('input, textarea, [contenteditable="true"], [role="textbox"]') && !item.element.querySelector(editorSelector));
  if (replyPhase) {
    const state = Symbol.for('oopzMoviesPlayer.helpReply');
    const sameReply = () => {
      const attempt = document[state];
      return !!attempt && attempt.id === replyId && attempt.domain === domain && attempt.channel === textChannel;
    };
    const countReplies = () => new Set(chatItems.filter(item => compact(item.text) === compact(message))
      .map(item => Math.round(item.rect.top / 6))).size;
    if (replyPhase === 'focus') {
      if (!composer) return status('没有确认配置频道的消息输入框，帮助未发送。');
      if (composer.element.matches(editorSelector)) composer.element.focus();
      else composer.element.click();
      await new Promise(resolve => setTimeout(resolve, 100));
      const focused = activeEditor();
      if (!focused || (focused.getBoundingClientRect().bottom < innerHeight * .65 && !focused.closest('flt-text-editing-host')))
        return status('没有确认消息输入框获得焦点，帮助未发送。');
      if ((focused.value ?? focused.textContent ?? '').trim()) return status('消息输入框已有草稿，帮助未发送。');
      document[state] = { id: replyId, domain, channel: textChannel, editor: focused };
      return { ...status('已确认配置频道的消息输入框。', true), matchingReplies: countReplies() };
    }
    if (!sameReply()) return status('网页频道或输入框已变化。');
    if (replyPhase === 'validate') {
      if (!editor || editor !== document[state].editor || (editor.value ?? editor.textContent ?? '').trim() !== message)
        return status('无法核对输入框内的帮助文字，未提交。');
      return status('已核对待发送的帮助文字。', true);
    }
    if (replyPhase === 'confirm' && countReplies() > baseline) {
      delete document[state];
      return status('已在内置 Oopz 网页频道读到帮助回复。', true);
    }
    return status('已提交帮助，等待频道回读。');
  }

  const seen = new Set();
  const commands = [];
  for (const item of chatItems.sort((a, b) => a.rect.top - b.rect.top)) {
    for (const line of item.text.normalize('NFKC').split(/\r?\n/)) {
      const command = line.trim();
      if (!command.startsWith('%') || command.length > 610) continue;
      const fingerprint = Math.round(item.rect.top / 6) + '|' + command;
      if (!seen.has(fingerprint)) { seen.add(fingerprint); commands.push(command); }
    }
  }
  return status('内置 Oopz 网页正在监听文字频道', true, commands);
}
