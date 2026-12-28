/**
 * Lumina Subtitle Engine
 * Supports: SRT, VTT, ASS/SSA, LRC
 * Features: Dual subtitles, swap, per-track offset, smart CJK encoding detection,
 *           5 presets + full style studio, A-B loop, single-cue repeat, blind mode,
 *           SRT export & Canvas burn-in rendering for screenshots.
 */

window.SubtitleEngine = (function () {
  const PRESETS = {
    classic: {
      name: '影院经典',
      fontSize: 30,
      secondaryScale: 0.78,
      primaryColor: '#FFFFFF',
      secondaryColor: '#D8DCE6',
      strokeWidth: 2,
      strokeColor: '#000000',
      shadowBlur: 6,
      bgOpacity: 0.38,
      bgBlur: 4,
      bold: false,
      bottomOffset: 8
    },
    minimal: {
      name: '纯净极简',
      fontSize: 28,
      secondaryScale: 0.75,
      primaryColor: '#FFFFFF',
      secondaryColor: '#C5CBD6',
      strokeWidth: 1.5,
      strokeColor: '#000000',
      shadowBlur: 8,
      bgOpacity: 0,
      bgBlur: 0,
      bold: false,
      bottomOffset: 7
    },
    amber: {
      name: '胶片琥珀',
      fontSize: 30,
      secondaryScale: 0.78,
      primaryColor: '#F7D060',
      secondaryColor: '#FFFFFF',
      strokeWidth: 2,
      strokeColor: '#000000',
      shadowBlur: 5,
      bgOpacity: 0.25,
      bgBlur: 2,
      bold: true,
      bottomOffset: 8
    },
    contrast: {
      name: '高对比黑底',
      fontSize: 30,
      secondaryScale: 0.8,
      primaryColor: '#FFFFFF',
      secondaryColor: '#E2E6EF',
      strokeWidth: 0,
      strokeColor: '#000000',
      shadowBlur: 0,
      bgOpacity: 0.82,
      bgBlur: 8,
      bold: false,
      bottomOffset: 8
    },
    study: {
      name: '外语精听',
      fontSize: 32,
      secondaryScale: 0.85,
      primaryColor: '#FFFFFF',
      secondaryColor: '#A8D8FF',
      strokeWidth: 2,
      strokeColor: '#000000',
      shadowBlur: 6,
      bgOpacity: 0.6,
      bgBlur: 6,
      bold: true,
      bottomOffset: 10
    }
  };

  function decodeBufferSmart(uint8Array, forcedEncoding = 'auto') {
    const bytes = uint8Array instanceof Uint8Array ? uint8Array : new Uint8Array(uint8Array);

    if (forcedEncoding && forcedEncoding !== 'auto') {
      try {
        return { text: new TextDecoder(forcedEncoding).decode(bytes), encoding: forcedEncoding };
      } catch {
        return { text: new TextDecoder('utf-8').decode(bytes), encoding: 'utf-8' };
      }
    }

    // BOM detection
    if (bytes.length >= 3 && bytes[0] === 0xef && bytes[1] === 0xbb && bytes[2] === 0xbf) {
      return { text: new TextDecoder('utf-8').decode(bytes.subarray(3)), encoding: 'utf-8' };
    }
    if (bytes.length >= 2 && bytes[0] === 0xff && bytes[1] === 0xfe) {
      return { text: new TextDecoder('utf-16le').decode(bytes.subarray(2)), encoding: 'utf-16le' };
    }
    if (bytes.length >= 2 && bytes[0] === 0xfe && bytes[1] === 0xff) {
      return { text: new TextDecoder('utf-16be').decode(bytes.subarray(2)), encoding: 'utf-16be' };
    }

    // Strict UTF-8 validation; fallback to GB18030 (covers GBK / GB2312)
    try {
      const text = new TextDecoder('utf-8', { fatal: true }).decode(bytes);
      return { text, encoding: 'utf-8' };
    } catch {
      try {
        const text = new TextDecoder('gb18030').decode(bytes);
        return { text, encoding: 'gb18030' };
      } catch {
        return { text: new TextDecoder('utf-8').decode(bytes), encoding: 'utf-8' };
      }
    }
  }

  function parseTimestamp(str) {
    const clean = str.trim().replace(',', '.');
    const parts = clean.split(':');
    if (parts.length === 3) {
      return parseFloat(parts[0]) * 3600 + parseFloat(parts[1]) * 60 + parseFloat(parts[2]);
    }
    if (parts.length === 2) {
      return parseFloat(parts[0]) * 60 + parseFloat(parts[1]);
    }
    return 0;
  }

  function stripTags(text) {
    return text
      .replace(/<[^>]+>/g, '')
      .replace(/\{\\[^}]*\}/g, '')
      .replace(/\\N|\\n/g, '\n')
      .replace(/\\h/g, ' ')
      .trim();
  }

  function parseSRTorVTT(raw) {
    const text = raw.replace(/\r\n/g, '\n').replace(/\r/g, '\n').replace(/^WEBVTT[^\n]*\n+/, '');
    const blocks = text.split(/\n{2,}/);
    const cues = [];
    for (const block of blocks) {
      const lines = block.trim().split('\n');
      if (!lines.length) continue;
      let timeLineIdx = lines.findIndex((l) => l.includes('-->'));
      if (timeLineIdx === -1) continue;
      const timeMatch = lines[timeLineIdx].match(/(\d{1,2}:?\d{2}:\d{2}[.,]\d{1,3})\s*-->\s*(\d{1,2}:?\d{2}:\d{2}[.,]\d{1,3})/);
      if (!timeMatch) continue;
      const start = parseTimestamp(timeMatch[1]);
      const end = parseTimestamp(timeMatch[2]);
      const body = stripTags(lines.slice(timeLineIdx + 1).join('\n'));
      if (body) {
        cues.push({ start, end, text: body, top: false });
      }
    }
    return cues.sort((a, b) => a.start - b.start);
  }

  function parseASS(raw) {
    const lines = raw.replace(/\r\n/g, '\n').replace(/\r/g, '\n').split('\n');
    const cues = [];
    let formatCols = ['Layer', 'Start', 'End', 'Style', 'Name', 'MarginL', 'MarginR', 'MarginV', 'Effect', 'Text'];

    for (const line of lines) {
      const trimmed = line.trim();
      if (trimmed.startsWith('Format:') && trimmed.includes('Text')) {
        formatCols = trimmed.slice(7).split(',').map((s) => s.trim());
      } else if (trimmed.startsWith('Dialogue:')) {
        const rest = trimmed.slice(9).trim();
        const parts = [];
        let cursor = 0;
        for (let i = 0; i < formatCols.length - 1; i++) {
          const idx = rest.indexOf(',', cursor);
          if (idx === -1) break;
          parts.push(rest.slice(cursor, idx).trim());
          cursor = idx + 1;
        }
        parts.push(rest.slice(cursor));

        const startIdx = formatCols.indexOf('Start');
        const endIdx = formatCols.indexOf('End');
        const textIdx = formatCols.indexOf('Text');
        if (startIdx < 0 || endIdx < 0 || textIdx < 0 || !parts[textIdx]) continue;

        const rawText = parts[textIdx];
        const isTop = /\\an[789]/.test(rawText);
        const cleanText = stripTags(rawText);
        if (!cleanText) continue;

        cues.push({
          start: parseTimestamp(parts[startIdx]),
          end: parseTimestamp(parts[endIdx]),
          text: cleanText,
          top: isTop
        });
      }
    }
    return cues.sort((a, b) => a.start - b.start);
  }

  function parseLRC(raw) {
    const lines = raw.replace(/\r\n/g, '\n').split('\n');
    const temp = [];
    const regex = /\[(\d{1,2}:\d{2}(?:\.\d{1,3})?)\](.*)/;
    for (const line of lines) {
      const m = line.match(regex);
      if (m && m[2].trim()) {
        temp.push({ start: parseTimestamp(m[1]), text: m[2].trim() });
      }
    }
    temp.sort((a, b) => a.start - b.start);
    return temp.map((item, i) => ({
      start: item.start,
      end: i + 1 < temp.length ? temp[i + 1].start : item.start + 4,
      text: item.text,
      top: false
    }));
  }

  function parseSubtitle(text, filename = '') {
    const lower = filename.toLowerCase();
    if (lower.endsWith('.ass') || lower.endsWith('.ssa') || text.includes('[Events]')) {
      return parseASS(text);
    }
    if (lower.endsWith('.lrc')) {
      return parseLRC(text);
    }
    return parseSRTorVTT(text);
  }

  function findActiveCues(cues, currentTime, offset = 0) {
    if (!cues || !cues.length) return [];
    const t = currentTime - offset;
    const res = [];
    for (let i = 0; i < cues.length; i++) {
      const c = cues[i];
      if (t >= c.start && t <= c.end) {
        res.push({ ...c, index: i });
      } else if (c.start > t) {
        break;
      }
    }
    return res;
  }

  function formatSRTTime(sec) {
    const s = Math.max(0, sec);
    const hrs = Math.floor(s / 3600);
    const mins = Math.floor((s % 3600) / 60);
    const secs = Math.floor(s % 60);
    const ms = Math.round((s - Math.floor(s)) * 1000);
    const pad = (n, l = 2) => String(n).padStart(l, '0');
    return `${pad(hrs)}:${pad(mins)}:${pad(secs)},${pad(ms, 3)}`;
  }

  function exportToSRT(primaryCues, secondaryCues, offsetP = 0, offsetS = 0) {
    const lines = [];
    primaryCues.forEach((cue, idx) => {
      const start = cue.start + offsetP;
      const end = cue.end + offsetP;
      const mid = (start + end) / 2;
      const secMatch = secondaryCues ? findActiveCues(secondaryCues, mid, offsetS) : [];
      const mergedText = secMatch.length
        ? `${cue.text}\n${secMatch.map((x) => x.text).join('\n')}`
        : cue.text;
      lines.push(`${idx + 1}\n${formatSRTTime(start)} --> ${formatSRTTime(end)}\n${mergedText}\n`);
    });
    return lines.join('\n');
  }

  function drawSubtitlesOnCanvas(ctx, width, height, primaryText, secondaryText, style) {
    if (!primaryText && !secondaryText) return;
    const scale = width / 1280;
    const pSize = Math.round((style.fontSize || 30) * scale);
    const sSize = Math.round(pSize * (style.secondaryScale || 0.78));
    const fontWeight = style.bold ? '700' : '500';
    const fontFam = style.fontFamily || 'sans-serif';

    const pLines = primaryText ? primaryText.split('\n') : [];
    const sLines = secondaryText ? secondaryText.split('\n') : [];
    const lineGap = Math.round((style.lineGap || 6) * scale);

    ctx.textAlign = 'center';
    ctx.textBaseline = 'bottom';

    const allMeasures = [];
    ctx.font = `${fontWeight} ${pSize}px ${fontFam}`;
    pLines.forEach((l) => allMeasures.push({ text: l, size: pSize, color: style.primaryColor || '#FFFFFF', w: ctx.measureText(l).width }));
    ctx.font = `${fontWeight} ${sSize}px ${fontFam}`;
    sLines.forEach((l) => allMeasures.push({ text: l, size: sSize, color: style.secondaryColor || '#D6DAE3', w: ctx.measureText(l).width }));

    const maxW = Math.max(...allMeasures.map((m) => m.w), 0);
    const totalH = allMeasures.reduce((acc, m) => acc + m.size * 1.32, 0) + (allMeasures.length - 1) * lineGap;
    const padX = 18 * scale;
    const padY = 10 * scale;
    const bottomY = height * (1 - (style.bottomOffset || 8) / 100);

    if ((style.bgOpacity || 0) > 0) {
      ctx.save();
      ctx.fillStyle = `rgba(0, 0, 0, ${style.bgOpacity})`;
      const rx = width / 2 - maxW / 2 - padX;
      const ry = bottomY - totalH - padY;
      ctx.beginPath();
      ctx.roundRect(rx, ry, maxW + padX * 2, totalH + padY * 2, 10 * scale);
      ctx.fill();
      ctx.restore();
    }

    let cursorY = bottomY;
    for (let i = allMeasures.length - 1; i >= 0; i--) {
      const m = allMeasures[i];
      ctx.save();
      ctx.font = `${fontWeight} ${m.size}px ${fontFam}`;
      ctx.shadowColor = 'rgba(0,0,0,0.85)';
      ctx.shadowBlur = (style.shadowBlur || 0) * scale;
      if ((style.strokeWidth || 0) > 0) {
        ctx.lineWidth = style.strokeWidth * 2 * scale;
        ctx.strokeStyle = style.strokeColor || '#000000';
        ctx.lineJoin = 'round';
        ctx.strokeText(m.text, width / 2, cursorY);
      }
      ctx.fillStyle = m.color;
      ctx.fillText(m.text, width / 2, cursorY);
      ctx.restore();
      cursorY -= m.size * 1.32 + lineGap;
    }
  }

  return {
    PRESETS,
    decodeBufferSmart,
    parseSubtitle,
    findActiveCues,
    exportToSRT,
    drawSubtitlesOnCanvas
  };
})();
