namespace ClassPilot.Core.ClassSite;

/// <summary>
/// v1.16.0：班级小站内联脚本（原生 JS，无任何外部依赖）。
/// 负责：实时时钟与当前课程倒计时、hash 路由个人主页（学生/老师）、传旨弹窗（离线禁用、在线 POST /api/site/decree）。
/// </summary>
public static partial class ClassSiteAssets
{
    public const string Js = """
(function () {
  'use strict';
  var DATA = null;
  try { DATA = JSON.parse(document.getElementById('site-data').textContent); } catch (e) { DATA = null; }
  if (!DATA) return;

  var $ = function (sel, root) { return (root || document).querySelector(sel); };
  var $$ = function (sel, root) { return Array.prototype.slice.call((root || document).querySelectorAll(sel)); };
  var esc = function (s) {
    return String(s == null ? '' : s).replace(/[&<>"']/g, function (c) {
      return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
    });
  };
  function pad2(n) { return (n < 10 ? '0' : '') + n; }
  function lsGet(k) { try { return localStorage.getItem(k) || ''; } catch (e) { return ''; } }
  function lsSet(k, v) { try { localStorage.setItem(k, v); } catch (e) { /* 隐私模式忽略 */ } }
  function todayStr(d) { return d.getFullYear() + '-' + pad2(d.getMonth() + 1) + '-' + pad2(d.getDate()); }

  var IS_ONLINE = (location.protocol === 'http:' || location.protocol === 'https:');
  var WEEK_CHARS = '日一二三四五六';
  var AV = [['#2563EB', '#1D4ED8'], ['#0EA5A4', '#0F766E'], ['#7C3AED', '#5B21B6'], ['#DB2777', '#9D174D'], ['#4F46E5', '#3730A3'],
            ['#0891B2', '#0E7490'], ['#C2410C', '#9A3412'], ['#15803D', '#166534'], ['#B91C1C', '#7F1D1D'], ['#0369A1', '#075985']];
  function hashOf(s) { var h = 0, t = String(s || ''); for (var i = 0; i < t.length; i++) h = (h * 31 + t.charCodeAt(i)) % 9973; return h; }
  function avatarHtml(name, initial, size) {
    var pair = AV[hashOf(name) % AV.length];
    return '<span class="avatar ' + (size || 'av-md') + '" style="background:linear-gradient(135deg,' + pair[0] + ',' + pair[1] + ')" aria-hidden="true">' + esc(initial || String(name || '?').charAt(0)) + '</span>';
  }
  function studentHref(key) { return '#/student/' + encodeURIComponent(key); }
  function teacherHref(id) { return '#/teacher/' + encodeURIComponent(id); }
  function statHtml(v, u, label) {
    return '<div class="stat-card"><div class="st-value">' + esc(v) + (u ? '<small>' + esc(u) + '</small>' : '') + '</div><div class="st-label">' + esc(label) + '</div></div>';
  }
  function chipsHtml(list, cls) {
    return (list || []).map(function (x) { return '<span class="chip ' + (cls || '') + '">' + esc(x) + '</span>'; }).join('');
  }
  function linkChips(list, kind) {
    return (list || []).map(function (x) {
      return '<a class="chip-link" href="' + (kind === 'teacher' ? teacherHref(x.key) : studentHref(x.key)) + '">' + esc(x.name) + '</a>';
    }).join('');
  }

  // ======================= 名单索引 =======================
  var people = [];
  (DATA.students || []).forEach(function (s) {
    people.push({ id: 's:' + s.key, kind: 'student', key: s.key, name: s.name, role: '同学', sub: s.studentId ? ('学号 ' + s.studentId) : '同学' });
  });
  (DATA.teachers || []).forEach(function (t) {
    people.push({ id: 't:' + t.id, kind: 'teacher', key: t.id, name: t.name, role: '老师', sub: (t.subject ? t.subject + ' · ' : '') + (t.role || '老师') });
  });
  function findPerson(kind, key) {
    var list = kind === 'student' ? (DATA.students || []) : (DATA.teachers || []);
    for (var i = 0; i < list.length; i++) {
      if (kind === 'student' ? list[i].key === key : list[i].id === key) return list[i];
    }
    return null;
  }

  // ======================= 实时时钟 / 实时课程 =======================
  function updateClock() {
    var now = new Date();
    var el = document.getElementById('liveClock');
    if (el) el.textContent = pad2(now.getHours()) + ':' + pad2(now.getMinutes()) + ':' + pad2(now.getSeconds()) + ' · 周' + WEEK_CHARS.charAt(now.getDay());
  }

  function updateLive() {
    var now = new Date();
    var box = document.getElementById('liveBox');
    if (!box) return;
    var label = document.getElementById('liveLabel'), course = document.getElementById('liveCourse'), meta = document.getElementById('liveMeta');
    var count = document.getElementById('liveCount'), countLabel = document.getElementById('liveCountLabel'), bar = document.getElementById('liveProgress');
    if (!label || !course || !meta || !count || !countLabel) return;
    var nowMin = now.getHours() * 60 + now.getMinutes() + now.getSeconds() / 60;
    var sameDay = todayStr(now) === DATA.todayDate;
    var stale = document.getElementById('staleNotice');
    if (!sameDay) {
      if (stale) stale.hidden = false;
      box.classList.add('is-break');
      label.textContent = '非今日数据';
      course.textContent = DATA.generatedAt ? ('数据生成于 ' + DATA.generatedAt) : '这份课表不是今天的';
      meta.textContent = '打开在线版或重新生成离线网页，即可查看今天的实时课程。';
      count.textContent = '--:--'; countLabel.textContent = '离线快照'; if (bar) bar.style.width = '0%';
      return;
    }
    if (stale) stale.hidden = true;
    var list = DATA.today || [];
    var cur = null, next = null;
    for (var i = 0; i < list.length; i++) {
      var it = list[i];
      if (it.startMinutes <= nowMin && nowMin < it.endMinutes) cur = it;
      if (!next && it.startMinutes > nowMin) next = it;
    }
    function mmss(sec) { sec = Math.max(0, Math.floor(sec)); return pad2(Math.floor(sec / 60)) + ':' + pad2(sec % 60); }
    if (cur) {
      box.classList.remove('is-break');
      label.textContent = '正在上课';
      course.textContent = cur.course;
      meta.textContent = cur.periodName + ' · ' + cur.start + ' – ' + cur.end;
      count.textContent = mmss((cur.endMinutes - nowMin) * 60);
      countLabel.textContent = '距下课';
      if (bar) bar.style.width = Math.max(0, Math.min(100, (nowMin - cur.startMinutes) / Math.max(1, cur.endMinutes - cur.startMinutes) * 100)).toFixed(1) + '%';
    } else if (next) {
      box.classList.add('is-break');
      label.textContent = '下一节';
      course.textContent = next.course;
      meta.textContent = next.periodName + ' · ' + next.start + ' – ' + next.end;
      count.textContent = mmss((next.startMinutes - nowMin) * 60);
      countLabel.textContent = '距上课';
      if (bar) bar.style.width = '0%';
    } else if (list.length) {
      box.classList.add('is-break');
      label.textContent = '已放学';
      course.textContent = '今天的课程都结束啦 🎉';
      meta.textContent = '好好休息，明天见！';
      count.textContent = '--:--'; countLabel.textContent = '今日结束'; if (bar) bar.style.width = '100%';
    } else {
      box.classList.add('is-break');
      label.textContent = '今日无课';
      course.textContent = '今天没有课程安排';
      meta.textContent = DATA.todayEmptyNote || '好好休息吧。';
      count.textContent = '--'; countLabel.textContent = '休息日'; if (bar) bar.style.width = '0%';
    }
    $$('#todayList .today-item').forEach(function (li) {
      var idx = parseInt(li.getAttribute('data-idx') || '-1', 10);
      var it = list[idx]; if (!it) return;
      li.classList.remove('now', 'next', 'done');
      var st = li.querySelector('.t-state');
      if (it.startMinutes <= nowMin && nowMin < it.endMinutes) { li.classList.add('now'); if (st) st.textContent = '进行中'; }
      else if (nowMin >= it.endMinutes) { li.classList.add('done'); if (st) st.textContent = '已结束'; }
      else if (it === next) { li.classList.add('next'); if (st) st.textContent = '下一节'; }
      else if (st) st.textContent = '';
    });
  }

  // ======================= 个人主页 =======================
  var homeView = document.getElementById('homeView');
  var personView = document.getElementById('personView');
  var currentPerson = null;

  function route() {
    var h = location.hash || '';
    var m = /^#\/(student|teacher)\/(.+)$/.exec(h);
    if (m) {
      var kind = m[1], key;
      try { key = decodeURIComponent(m[2]); } catch (e) { key = m[2]; }
      var p = findPerson(kind, key);
      if (p) { showPerson(kind, p); return; }
      showToast('没有找到这位同学或老师');
    }
    showHome();
  }

  function showHome() {
    currentPerson = null;
    document.body.classList.remove('is-person');
    if (personView) { personView.hidden = true; personView.innerHTML = ''; }
    if (homeView) homeView.hidden = false;
    document.title = (DATA.className || '班级') + ' · ' + (DATA.siteTitle || '班级小站');
    updateLive();
  }

  function showPerson(kind, p) {
    currentPerson = { kind: kind, key: kind === 'student' ? p.key : p.id };
    document.body.classList.add('is-person');
    if (homeView) homeView.hidden = true;
    if (personView) {
      personView.hidden = false;
      personView.innerHTML = kind === 'student' ? renderStudentPage(p) : renderTeacherPage(p);
    }
    document.title = p.name + ' · ' + (DATA.className || '班级小站');
    window.scrollTo(0, 0);
    $$('[data-person-act]', personView).forEach(function (b) {
      b.addEventListener('click', function () {
        var act = b.getAttribute('data-person-act');
        var target = { kind: kind, key: currentPerson.key };
        if (act === 'wish') {
          openDecree({ targets: [target], text: '生日快乐！🎂 ' + p.name + '，愿你新的一岁天天开心、万事顺意、越来越棒！' });
        } else {
          openDecree({ targets: [target] });
        }
      });
    });
  }

  function personalLine(s) {
    if (s.hasBirthday && s.daysToBirthday === 0) return '今天是 TA 的生日，一起祝 TA 生日快乐吧！🎉';
    if (s.dutyToday && s.dutyToday.length) return '今天轮到 TA 值日：' + s.dutyToday.join('、') + '，记得说一声谢谢。';
    return '每一位同学都是班级里独一无二的存在，愿 TA 每天都闪闪发光。';
  }

  function renderStudentPage(s) {
    var badges = s.badges || [];
    // ---- 生日 ----
    var bdayHtml;
    if (s.hasBirthday) {
      bdayHtml = '<div class="big-bday"><div><div class="bb-date">' + esc(s.birthdayText) + '</div><div class="bb-sub">' + esc(s.zodiac || '') + (s.ageNext ? ' · 即将 ' + s.ageNext + ' 岁' : '') + '</div></div>' +
        '<div style="flex:1;min-width:150px"><span class="chip gold">' + esc(s.birthdayCountdownText) + '</span>' +
        (s.sameBirthdayNames && s.sameBirthdayNames.length ? '<div class="bb-sub" style="margin-top:8px">和 ' + esc(s.sameBirthdayNames.join('、')) + ' 同一天生日</div>' : '') +
        '</div></div>';
      if (s.daysToBirthday >= 0 && s.daysToBirthday <= 30) {
        bdayHtml += '<div style="margin-top:12px"><button class="btn btn-primary btn-sm" type="button" data-person-act="wish">🎂 送 TA 生日祝福</button></div>';
      }
    } else {
      bdayHtml = '<div class="person-empty">暂未录入生日。老师可以在主端花名册里补充，补充后这里会显示生日倒计时。</div>';
    }
    // ---- 值日 ----
    var dutyHtml = '';
    if (s.dutyToday && s.dutyToday.length) {
      dutyHtml += '<div class="kv"><span class="k">今日岗位</span><span class="v"><span class="chip gold">' + esc(s.dutyToday.join('、')) + '</span>' + (s.dutyGroupName ? ' <span class="dim">（' + esc(s.dutyGroupName) + '）</span>' : '') + '</span></div>';
    } else {
      dutyHtml += '<div class="kv"><span class="k">今日岗位</span><span class="v">今天不轮值，安心学习 😊</span></div>';
    }
    if (s.dutyWeek && s.dutyWeek.length) {
      dutyHtml += '<div class="kv"><span class="k">本周安排</span><span class="v">' + s.dutyWeek.map(function (x) { return '<span class="chip" style="margin:2px 4px 2px 0">' + esc(x) + '</span>'; }).join('') + '</span></div>';
    }
    dutyHtml += '<div class="kv"><span class="k">值日打卡</span><span class="v">' + (s.dutyCheckInCount > 0 ? '已打卡 <b>' + s.dutyCheckInCount + '</b> 次' + (s.lastDutyText ? '，最近一次：' + esc(s.lastDutyText) : '') : '还没有打卡记录') + '</span></div>';
    // ---- 座位 ----
    var seatHtml;
    if (s.seat) {
      var rows = [];
      if (s.seat.front && s.seat.front.length) rows.push(['前面', linkChips(s.seat.front, 'student')]);
      rows.push(['我的座位', '<span class="seat-tag me">' + esc(s.name) + '</span>']);
      if (s.seat.back && s.seat.back.length) rows.push(['后面', linkChips(s.seat.back, 'student')]);
      seatHtml = '<div class="kv"><span class="k">座位</span><span class="v">' + esc(s.seat.label) + '</span></div>' +
        '<div class="kv"><span class="k">同桌</span><span class="v">' + ((s.seat.deskMates && s.seat.deskMates.length) ? linkChips(s.seat.deskMates, 'student') : '<span class="dim">暂无同桌</span>') + '</span></div>' +
        '<div class="seat-map" style="margin-top:6px">' + rows.map(function (r) { return '<div class="seat-row"><span class="sr-label">' + r[0] + '</span>' + r[1] + '</div>'; }).join('') + '</div>';
    } else {
      seatHtml = '<div class="person-empty">暂无座位表数据。老师在主端排好座位后，这里会出现 TA 的座位、同桌和前后桌。</div>';
    }
    // ---- 徽章 ----
    var badgesHtml;
    if (badges.length) {
      badgesHtml = '<div class="badge-mini-list">' + badges.map(function (b) {
        return '<div class="badge-mini"><span class="bm-icon">' + esc(b.icon || '🏅') + '</span><div><div class="bm-title">' + esc(b.title) + (b.category ? '<span class="chip gold">' + esc(b.category) + '</span>' : '') + '</div><div class="bm-desc">' + esc(b.description) + '</div></div></div>';
      }).join('') + '</div>';
    } else {
      badgesHtml = '<div class="person-empty">本学期还没有获得徽章，继续加油，下一枚徽章正在路上！</div>';
    }
    var stats = '<div class="stat-grid">' +
      statHtml(s.points, '分', '课堂积分') +
      statHtml(s.growthLevel ? ('Lv.' + s.growthLevel) : '—', s.growthLevelTitle || '', '成长等级') +
      statHtml(s.pickCount || 0, '次', '被抽中次数') +
      statHtml(s.dutyCheckInCount || 0, '次', '值日打卡') + '</div>';
    var chips = '<span class="chip gold">学生</span>' + (s.studentId ? '<span class="chip">学号 ' + esc(s.studentId) + '</span>' : '') +
      chipsHtml(s.roles, 'mint') +
      (s.growthLevel ? '<span class="chip pink">Lv.' + s.growthLevel + ' ' + esc(s.growthLevelTitle || '') + '</span>' : '') +
      (badges.length ? '<span class="chip">🏅 ' + badges.length + ' 枚徽章</span>' : '') +
      (s.dutyGroupName ? '<span class="chip line">' + esc(s.dutyGroupName) + '</span>' : '');
    return '<div class="wrap">' +
      '<a class="back-link" href="#/">← 返回首页</a>' +
      '<section class="person-hero card">' + avatarHtml(s.name, s.initial, 'av-xl') +
      '<div class="ph-main"><h1>' + esc(s.name) + '</h1><div class="ph-chips">' + chips + '</div>' +
      '<div class="ph-quote">' + esc(personalLine(s)) + '</div></div>' +
      '<div class="ph-actions"><button class="btn btn-primary" type="button" data-person-act="decree">✉️ 给 TA 传旨</button>' +
      (s.hasBirthday && s.daysToBirthday >= 0 && s.daysToBirthday <= 30 ? '<button class="btn" type="button" data-person-act="wish">🎂 送生日祝福</button>' : '') +
      '</div></section>' +
      stats +
      '<div class="person-grid">' +
      '<section class="card info-card"><h3>🎂 生日</h3>' + bdayHtml + '</section>' +
      '<section class="card info-card"><h3>🧹 值日安排</h3>' + dutyHtml + '</section>' +
      '<section class="card info-card"><h3>🪑 座位与同桌</h3>' + seatHtml + '</section>' +
      '<section class="card info-card"><h3>🏅 学期徽章 <span class="ic-more">正面鼓励 · 不排名</span></h3>' + badgesHtml + '</section>' +
      '</div></div>';
  }

  function renderTeacherPage(t) {
    var stats = '';
    if (t.subject) {
      stats = '<div class="stat-grid" style="grid-template-columns:repeat(3,minmax(0,1fr))">' +
        statHtml(t.subject, '', '任教学科') +
        statHtml((t.courses || []).length, '门', '课表任教课程') +
        statHtml(t.weeklyPeriods || 0, '节', '每周课时') + '</div>';
    }
    var bdayHtml;
    if (t.hasBirthday) {
      bdayHtml = '<div class="big-bday"><div><div class="bb-date">' + esc(t.birthdayText) + '</div><div class="bb-sub">' + esc(t.zodiac || '') + (t.ageNext ? ' · 即将 ' + t.ageNext + ' 岁' : '') + '</div></div>' +
        '<div style="flex:1;min-width:150px"><span class="chip gold">' + esc(t.birthdayCountdownText) + '</span></div></div>' +
        (t.daysToBirthday >= 0 && t.daysToBirthday <= 30 ? '<div style="margin-top:12px"><button class="btn btn-primary btn-sm" type="button" data-person-act="wish">🎂 送老师生日祝福</button></div>' : '');
    } else {
      bdayHtml = '<div class="person-empty">暂未录入生日。老师可以在主端「生日与纪念日」里补充。</div>';
    }
    var coursesHtml;
    if (t.courses && t.courses.length) {
      coursesHtml = '<div class="kv"><span class="k">任教课程</span><span class="v">' + t.courses.map(function (c) { return '<span class="chip mint" style="margin:2px 5px 2px 0">' + esc(c) + '</span>'; }).join('') + '</span></div>' +
        '<div class="kv"><span class="k">每周课时</span><span class="v">约 ' + (t.weeklyPeriods || 0) + ' 节（按当前课表统计）</span></div>';
    } else {
      coursesHtml = '<div class="person-empty">' + (t.subject ? '暂未在课表里匹配到与「' + esc(t.subject) + '」相关的课程。' : '未填写任教学科。') + '老师可以在主端把任教学科写成与课表一致的课程名。</div>';
    }
    var chips = '<span class="chip gold">老师</span>' + (t.subject ? '<span class="chip mint">' + esc(t.subject) + '</span>' : '') + (t.role ? '<span class="chip pink">' + esc(t.role) + '</span>' : '');
    return '<div class="wrap">' +
      '<a class="back-link" href="#/">← 返回首页</a>' +
      '<section class="person-hero card">' + avatarHtml(t.name, t.initial, 'av-xl') +
      '<div class="ph-main"><h1>' + esc(t.name) + '</h1><div class="ph-chips">' + chips + '</div>' +
      '<div class="ph-quote">感谢老师一路的陪伴与教导 🌷</div></div>' +
      '<div class="ph-actions"><button class="btn btn-primary" type="button" data-person-act="decree">✉️ 给老师传旨</button>' +
      (t.hasBirthday && t.daysToBirthday >= 0 && t.daysToBirthday <= 30 ? '<button class="btn" type="button" data-person-act="wish">🎂 送生日祝福</button>' : '') +
      '</div></section>' +
      stats +
      '<div class="person-grid">' +
      '<section class="card info-card"><h3>👩‍🏫 老师简介</h3>' + (t.bio ? '<div style="white-space:pre-wrap;word-break:break-word;font-size:14.5px">' + esc(t.bio) + '</div>' : '<div class="person-empty">老师还没有填写简介。</div>') + '</section>' +
      '<section class="card info-card"><h3>🎂 生日</h3>' + bdayHtml + '</section>' +
      '<section class="card info-card" style="grid-column:1 / -1"><h3>📚 任教课程</h3>' + coursesHtml + '</section>' +
      '</div></div>';
  }

  // ======================= 传旨弹窗 =======================
  var modal = document.getElementById('decreeModal');
  var senderInput = document.getElementById('decreeSender');
  var textInput = document.getElementById('decreeText');
  var grid = document.getElementById('recipientGrid');
  var searchInput = document.getElementById('recipientSearch');
  var picked = {};
  var sessionSender = '';
  var sessionToken = '';
  var submitting = false;
  var lastFocus = null;

  function apiUrl(name) {
    var p = location.pathname.replace(/\/+$/, '');
    if (/\/site$/i.test(p)) p = p.slice(0, -4); else p = p.replace(/[^\/]*$/, '');
    if (p.charAt(0) !== '/') p = '/' + p;
    if (p.charAt(p.length - 1) !== '/') p += '/';
    return p + name;
  }

  function setHint(text, cls) {
    var el = document.getElementById('decreeHint');
    if (!el) return;
    el.textContent = text || '';
    el.className = 'hint' + (cls ? ' ' + cls : '');
  }

  function showToast(text, ok, ms) {
    var el = document.getElementById('toast');
    if (!el) return;
    el.textContent = text;
    el.className = 'toast' + (ok ? ' ok' : '');
    el.hidden = false;
    clearTimeout(showToast._t);
    showToast._t = setTimeout(function () { el.hidden = true; }, ms || 2600);
  }

  function setSenderHint() {
    var el = document.getElementById('senderHint');
    if (!el) return;
    if (!IS_ONLINE) { el.textContent = '离线浏览：只能浏览，不能传旨。'; return; }
    if (sessionSender) { el.textContent = '已登录：发送人以当前登录身份为准（服务器会忽略任何自填的发送人）。'; return; }
    el.textContent = '未登录：请先在手机遥控页输入配对码登录，再来小站发传旨。';
  }

  // 传旨入口是否可用：仅在线版 + 已通过 /api/state 校验的登录会话。离线 file:// 与未登录在线访客都不可提交。
  function canSubmitDecree() { return IS_ONLINE && !!sessionSender; }

  function updateDecreeGateNote() {
    var note = document.getElementById('decreeOfflineNote');
    if (!note) return;
    if (IS_ONLINE) {
      if (sessionSender) { note.hidden = true; note.innerHTML = ''; return; }
      note.hidden = false;
      var loginHref = apiUrl('');
      note.innerHTML = '<b>请先登录手机遥控，再来小站传旨</b><br>请先在手机遥控页输入配对码登录，再来小站发传旨。发送人将以登录身份为准，不能自填；提交后需老师审核通过才会送达。<br>' +
        '<a class="btn btn-sm" style="margin-top:8px" href="' + esc(loginHref) + '">去手机遥控页登录</a>';
      return;
    }
    note.hidden = false;
    var addr = DATA.onlineUrl || '';
    var scheme = location.protocol === 'https:' ? 'https' : 'http';
    var sep = ':' + '/' + '/';
    if (addr) {
      note.innerHTML = '<b>离线浏览不能传旨</b>，请用班级局域网 / 主端打开在线版并登录手机遥控。<br>在线版地址（需与主端在同一局域网）：<span class="online-addr">' + esc(scheme + sep + addr) + '</span><br><span class="dim">若打不开，请在主端「设置 → 班级小站」查看最新在线地址，并确认主端「手机遥控」服务与「在线班级小站」已开启。</span>';
    } else {
      note.innerHTML = '<b>离线浏览不能传旨</b>，请用班级局域网 / 主端打开在线版并登录手机遥控。<br><span class="dim">在线版地址可在主端「设置 → 班级小站」中查看（需先开启主端「手机遥控」服务与在线班级小站）。</span>';
    }
  }

  // 把当前登录会话状态应用到传旨弹窗（打开时 / /api/state 返回后调用）。
  function applyDecreeState() {
    if (senderInput) {
      senderInput.value = sessionSender || '';
      senderInput.readOnly = true;
      senderInput.placeholder = sessionSender ? '' : (IS_ONLINE ? '未登录（请先在手机遥控页登录）' : '离线浏览不可用');
    }
    setSenderHint();
    updateDecreeGateNote();
    var btn = document.getElementById('decreeSubmit');
    if (btn) {
      if (submitting) return;
      if (!IS_ONLINE) { btn.disabled = true; btn.textContent = '离线浏览不能传旨'; }
      else if (!sessionSender) { btn.disabled = true; btn.textContent = '请先登录后传旨'; }
      else { btn.disabled = false; btn.textContent = '提交传旨（待老师审核）'; }
    }
  }

  function renderGrid() {
    if (!grid) return;
    var q = ((searchInput && searchInput.value) || '').trim().toLowerCase();
    var html = '';
    people.forEach(function (p) {
      if (q && p.name.toLowerCase().indexOf(q) < 0 && (p.sub || '').toLowerCase().indexOf(q) < 0) return;
      var on = !!picked[p.id];
      html += '<label class="pick-item' + (on ? ' is-picked' : '') + (p.kind === 'teacher' ? ' is-teacher' : '') + '">' +
        '<input type="checkbox" data-pid="' + esc(p.id) + '"' + (on ? ' checked' : '') + '><span>' + esc(p.name) + '</span><span class="pi-role">' + esc(p.role) + '</span></label>';
    });
    grid.innerHTML = html || '<span class="dim" style="font-size:12.5px;padding:4px">没有匹配的收件人</span>';
    $$('input[type=checkbox]', grid).forEach(function (cb) {
      cb.addEventListener('change', function () {
        var pid = cb.getAttribute('data-pid');
        if (cb.checked) picked[pid] = true; else delete picked[pid];
        var lab = cb.parentNode;
        if (lab && lab.classList) lab.classList.toggle('is-picked', cb.checked);
        updatePickedSummary();
      });
    });
  }

  function pickedPeople() { return people.filter(function (p) { return !!picked[p.id]; }); }

  function updatePickedSummary() {
    var list = pickedPeople();
    var el = document.getElementById('pickedSummary');
    var count = document.getElementById('recipientCount');
    if (count) count.textContent = '已选 ' + list.length + ' 人';
    if (el) {
      el.textContent = list.length
        ? ('将传给：' + list.map(function (p) { return p.name; }).join('、'))
        : '还没有选择收件人，可以在上面点选一位或多位同学或老师。';
    }
  }

  function renderTemplates(hasBirthdayTarget) {
    var row = document.getElementById('templateRow');
    if (!row) return;
    var list = [];
    if (hasBirthdayTarget) list.push('生日快乐！🎂 愿你天天开心、万事顺意！');
    list = list.concat(['加油！你一定可以的 💪', '谢谢你的帮助 🙏', '你今天的表现真棒 🌟', '继续保持，未来可期 ✨', '今天也要开心呀 😊']);
    row.innerHTML = list.map(function (t) { return '<button type="button" class="template-chip">' + esc(t) + '</button>'; }).join('');
    $$('.template-chip', row).forEach(function (b) {
      b.addEventListener('click', function () {
        if (!textInput) return;
        textInput.value = b.textContent || '';
        updateTextCount();
        textInput.focus();
        setHint('');
      });
    });
  }

  function updateTextCount() {
    var el = document.getElementById('textCount');
    if (el && textInput) el.textContent = String(textInput.value.length);
  }

  function openDecree(opts) {
    if (!modal) return;
    opts = opts || {};
    lastFocus = document.activeElement;
    picked = {};
    var targets = opts.targets || (currentPerson ? [currentPerson] : []);
    var hasBirthdayTarget = false;
    targets.forEach(function (t) {
      var pid = (t.kind === 'student' ? 's:' + t.key : 't:' + t.key);
      var p = people.filter(function (x) { return x.id === pid; })[0];
      if (!p) return;
      picked[p.id] = true;
      if (t.kind === 'student') {
        var s = findPerson('student', t.key);
        if (s && s.hasBirthday && s.daysToBirthday === 0) hasBirthdayTarget = true;
      }
    });
    setHint('');
    applyDecreeState();
    if (searchInput) searchInput.value = '';
    renderGrid();
    renderTemplates(hasBirthdayTarget);
    updatePickedSummary();
    if (textInput) { textInput.value = opts.text || ''; updateTextCount(); }
    modal.hidden = false;
    document.body.style.overflow = 'hidden';
    setTimeout(function () {
      try {
        if (textInput && canSubmitDecree()) textInput.focus();
      } catch (e) { /* ignore */ }
    }, 30);
  }

  function closeDecree() {
    if (!modal) return;
    modal.hidden = true;
    document.body.style.overflow = '';
    try { if (lastFocus && lastFocus.focus) lastFocus.focus(); } catch (e) { /* ignore */ }
  }

  function submitDecree() {
    if (submitting) return;
    if (!IS_ONLINE) { setHint('离线浏览不能传旨，请用班级局域网/主端打开在线版并登录。', 'err'); return; }
    if (!sessionSender) { setHint('请先在手机遥控页输入配对码登录，再来小站发传旨。', 'err'); return; }
    var text = ((textInput && textInput.value) || '').replace(/\r\n/g, '\n').trim();
    var list = pickedPeople();
    if (!list.length) { setHint('请至少选择一位收件人。', 'err'); return; }
    if (!text) { setHint('请写下传旨内容。', 'err'); if (textInput) textInput.focus(); return; }
    if (text.length > 500) { setHint('传旨内容不能超过 500 字。', 'err'); return; }
    var clientId = lsGet('classpilot_site_client_id');
    if (!clientId) {
      clientId = 'site-' + Date.now().toString(36) + '-' + Math.random().toString(36).slice(2, 10);
      lsSet('classpilot_site_client_id', clientId);
    }
    // 不发送自填发送人：发送人由服务端按当前登录会话的显示名写入（即使带了 sender 也会被服务端忽略）。
    var payload = { recipients: list.map(function (p) { return p.name; }), text: text, clientId: clientId };
    submitting = true;
    var btn = document.getElementById('decreeSubmit');
    if (btn) { btn.disabled = true; btn.textContent = '正在提交…'; }
    setHint('正在提交到主端，等待老师审核…');
    // 携带登录会话令牌：主端用 X-ClassPilot-Token 校验会话，并以会话显示名作为发送人。
    fetch(apiUrl('api/site/decree'), { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-ClassPilot-Token': sessionToken }, body: JSON.stringify(payload) })
      .then(function (r) {
        return r.json().catch(function () { return { ok: false, error: '主端返回异常（HTTP ' + r.status + '）' }; })
          .then(function (j) { if (!r.ok && j && !j.error) j.error = '提交失败（HTTP ' + r.status + '）'; return j; });
      })
      .then(function (j) {
        submitting = false;
        if (j && j.ok) {
          setHint('传旨已提交，等待老师审核后送达 ✉️', 'ok');
          if (textInput) { textInput.value = ''; updateTextCount(); }
          showToast('已提交，等待老师审核 ✉️', true, 2800);
          setTimeout(closeDecree, 800);
        } else {
          if (j && j.reason === 'login_required') { sessionSender = ''; sessionToken = ''; }
          setHint((j && j.error) ? j.error : '提交失败，请稍后再试。', 'err');
          applyDecreeState();
        }
      })
      .catch(function () {
        submitting = false;
        setHint('提交失败：无法连接主端，请确认与主端在同一局域网且主端「手机遥控」服务正在运行。', 'err');
        applyDecreeState();
      });
  }

  function detectSession() {
    if (!IS_ONLINE) { applyDecreeState(); return; }
    var token = '';
    try { var m = /[?&]token=([^&#]+)/.exec(location.search); if (m) token = decodeURIComponent(m[1]); } catch (e) { token = ''; }
    if (!token) token = lsGet('classpilot_remote_token');
    if (!token) { sessionSender = ''; sessionToken = ''; applyDecreeState(); return; }
    sessionToken = token;
    fetch(apiUrl('api/state'), { headers: { 'X-ClassPilot-Token': token } })
      .then(function (r) { return r.json(); })
      .then(function (j) {
        if (j && j.ok) {
          lsSet('classpilot_remote_token', token); // 记住已校验的登录令牌，下次打开小站仍可识别登录身份
          sessionSender = String(j.ownerName || j.roleName || '').trim().slice(0, 20);
        } else {
          sessionSender = '';
          sessionToken = '';
        }
        applyDecreeState();
      })
      .catch(function () { sessionSender = ''; sessionToken = ''; applyDecreeState(); });
  }

  function bindEvents() {
    var ids = ['topDecreeBtn', 'heroDecreeBtn'];
    ids.forEach(function (id) {
      var b = document.getElementById(id);
      if (b) b.addEventListener('click', function () { openDecree({}); });
    });
    var closeBtn = document.getElementById('decreeClose');
    if (closeBtn) closeBtn.addEventListener('click', closeDecree);
    var cancelBtn = document.getElementById('decreeCancel');
    if (cancelBtn) cancelBtn.addEventListener('click', closeDecree);
    if (modal) modal.addEventListener('click', function (e) { if (e.target === modal) closeDecree(); });
    document.addEventListener('keydown', function (e) {
      if ((e.key === 'Escape' || e.key === 'Esc') && modal && !modal.hidden) closeDecree();
    });
    if (searchInput) searchInput.addEventListener('input', renderGrid);
    var pickAll = document.getElementById('pickAll');
    if (pickAll) pickAll.addEventListener('click', function () {
      var q = ((searchInput && searchInput.value) || '').trim().toLowerCase();
      people.forEach(function (p) { if (!q || p.name.toLowerCase().indexOf(q) >= 0 || (p.sub || '').toLowerCase().indexOf(q) >= 0) picked[p.id] = true; });
      renderGrid(); updatePickedSummary();
    });
    var pickClear = document.getElementById('pickClear');
    if (pickClear) pickClear.addEventListener('click', function () { picked = {}; renderGrid(); updatePickedSummary(); });
    if (textInput) textInput.addEventListener('input', function () { updateTextCount(); setHint(''); });
    if (senderInput) senderInput.addEventListener('input', function () { setHint(''); });
    var submit = document.getElementById('decreeSubmit');
    if (submit) submit.addEventListener('click', submitDecree);
  }

  function tick() {
    updateClock();
    if (!currentPerson) updateLive();
  }

  bindEvents();
  detectSession();
  window.addEventListener('hashchange', route);
  route();
  updateClock();
  updateLive();
  setInterval(tick, 1000);
})();
""";
}
