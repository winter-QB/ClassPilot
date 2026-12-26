namespace ClassPilot.Core.ClassSite;

/// <summary>v1.16.0：班级小站内联样式（完全自包含，不引用任何外部字体/图片/脚本）。</summary>
public static partial class ClassSiteAssets
{
    public const string Css = """
*,*::before,*::after{box-sizing:border-box}
html{scroll-behavior:smooth;scroll-padding-top:86px}
body{margin:0;min-height:100vh;color:#fff;background:#0a1e4a;font-family:"HarmonyOS Sans SC","PingFang SC","Microsoft YaHei","Noto Sans SC",system-ui,-apple-system,"Segoe UI",sans-serif;font-size:15px;line-height:1.65;-webkit-font-smoothing:antialiased;text-rendering:optimizeLegibility}
body::before{content:"";position:fixed;inset:0;z-index:-2;background:radial-gradient(900px 600px at 88% -8%,rgba(89,152,255,.72) 0%,rgba(89,152,255,0) 62%),radial-gradient(800px 620px at -8% 18%,rgba(49,127,255,.5) 0%,rgba(49,127,255,0) 58%),linear-gradient(160deg,#06122e 0%,#0c2a6b 42%,#1547b8 100%)}
body::after{content:"";position:fixed;inset:0;z-index:-1;pointer-events:none;opacity:.5;background-image:radial-gradient(rgba(255,255,255,.16) 1px,transparent 1.3px);background-size:36px 36px;-webkit-mask-image:linear-gradient(to bottom,rgba(0,0,0,.85),transparent 72%);mask-image:linear-gradient(to bottom,rgba(0,0,0,.85),transparent 72%)}
a{color:inherit;text-decoration:none}
button,input,textarea{font:inherit;color:inherit}
button{cursor:pointer}
h1,h2,h3,h4,p,ul,ol{margin:0}
ul,ol{padding:0;list-style:none}
.wrap{width:100%;max-width:1180px;margin:0 auto;padding-left:22px;padding-right:22px}
.dim{color:rgba(255,255,255,.64)}
.gold{color:#ffe08a}
[hidden]{display:none !important}
:focus-visible{outline:2px solid #FFD166;outline-offset:2px;border-radius:8px}
::selection{background:rgba(255,209,102,.45);color:#fff}

/* ---------- 顶部导航 ---------- */
.topbar{position:sticky;top:0;z-index:50;background:rgba(7,20,52,.74);backdrop-filter:blur(18px) saturate(150%);-webkit-backdrop-filter:blur(18px) saturate(150%);border-bottom:1px solid rgba(255,255,255,.12)}
.bar{display:flex;align-items:center;gap:14px;height:64px}
.brand{display:flex;align-items:center;gap:10px;flex-shrink:0}
.brand-dot{width:36px;height:36px;border-radius:12px;display:grid;place-items:center;background:linear-gradient(135deg,#3b82f6,#1d4ed8);font-size:19px;box-shadow:0 6px 16px rgba(0,0,0,.25)}
.brand-text{display:flex;flex-direction:column;line-height:1.22}
.brand-text b{font-size:16px;letter-spacing:.5px;color:#fff}
.brand-text small{font-size:11.5px;color:rgba(255,255,255,.68);max-width:130px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.navlinks{display:flex;gap:2px;flex:1;overflow-x:auto;scrollbar-width:none;justify-content:center}
.navlinks::-webkit-scrollbar{display:none}
.navlinks a{padding:6px 12px;border-radius:999px;font-size:13.5px;color:rgba(255,255,255,.84);white-space:nowrap;transition:background .2s,color .2s}
.navlinks a:hover{background:rgba(255,255,255,.15);color:#fff}
.top-right{display:flex;align-items:center;gap:10px;flex-shrink:0}
.clock{font-variant-numeric:tabular-nums;font-size:13.5px;color:rgba(255,255,255,.88);white-space:nowrap}
body.is-person .navlinks{visibility:hidden}

/* ---------- 按钮 / 标签 ---------- */
.btn{display:inline-flex;align-items:center;justify-content:center;gap:6px;padding:9px 18px;border-radius:999px;border:1px solid rgba(255,255,255,.28);background:rgba(255,255,255,.10);color:#fff;font-weight:600;font-size:14px;line-height:1.4;transition:transform .15s,background .2s,box-shadow .2s;white-space:nowrap}
.btn:hover{background:rgba(255,255,255,.2);transform:translateY(-1px)}
.btn:active{transform:translateY(0)}
.btn-primary{background:linear-gradient(135deg,#FFE08A,#FFC24D);color:#10214E;border-color:transparent;box-shadow:0 8px 20px rgba(255,190,60,.28)}
.btn-primary:hover{background:linear-gradient(135deg,#FFE9A6,#FFD06B);box-shadow:0 10px 26px rgba(255,190,60,.4)}
.btn-sm{padding:6px 14px;font-size:13px}
.btn[disabled]{opacity:.45;cursor:not-allowed;transform:none;box-shadow:none}
.chip{display:inline-flex;align-items:center;gap:5px;padding:3px 11px;border-radius:999px;background:rgba(255,255,255,.14);color:#fff;font-size:12.5px;font-weight:600;white-space:nowrap;line-height:1.7}
.chip.gold{background:rgba(255,209,102,.24);color:#FFE7A8}
.chip.mint{background:rgba(127,231,196,.2);color:#C9F7E6}
.chip.pink{background:rgba(255,168,192,.22);color:#FFD3DF}
.chip.line{background:transparent;border:1px solid rgba(255,255,255,.3)}
.chip-link{display:inline-flex;align-items:center;gap:4px;padding:2px 10px;border-radius:999px;background:rgba(255,255,255,.13);color:#fff;font-size:12.5px;font-weight:600;margin:2px 4px 2px 0;transition:background .2s}
.chip-link:hover{background:rgba(255,255,255,.28)}

/* ---------- 卡片 / 布局 ---------- */
.card{background:linear-gradient(160deg,rgba(255,255,255,.13) 0%,rgba(255,255,255,.07) 100%);border:1px solid rgba(255,255,255,.17);border-radius:22px;box-shadow:0 18px 46px rgba(3,12,40,.3);backdrop-filter:blur(12px);-webkit-backdrop-filter:blur(12px);padding:22px}
.sec{margin-top:40px;scroll-margin-top:82px}
.sec-head{display:flex;align-items:flex-end;justify-content:space-between;gap:14px;margin-bottom:14px;flex-wrap:wrap}
.sec-head h2{font-size:23px;letter-spacing:.5px;display:flex;align-items:center;gap:9px}
.sec-head p{font-size:13px;color:rgba(255,255,255,.7);margin-top:3px}
.sec-more{font-size:13px;color:rgba(255,255,255,.8)}
.grid{display:grid;gap:18px}
.g-2{grid-template-columns:repeat(2,minmax(0,1fr))}
.g-3{grid-template-columns:repeat(3,minmax(0,1fr))}
.g-4{grid-template-columns:repeat(4,minmax(0,1fr))}
.empty{padding:18px 6px;text-align:center;color:rgba(255,255,255,.66);font-size:13.5px;background:rgba(255,255,255,.05);border:1px dashed rgba(255,255,255,.2);border-radius:14px}

/* ---------- 首页 Hero ---------- */
.hero{display:grid;grid-template-columns:minmax(0,1.45fr) minmax(0,1fr);gap:18px;margin-top:24px}
.hero-main{position:relative;overflow:hidden;padding:28px 28px 24px}
.hero-main::after{content:"";position:absolute;right:-70px;top:-90px;width:280px;height:280px;border-radius:50%;background:radial-gradient(circle,rgba(255,209,102,.27) 0%,rgba(255,209,102,0) 68%);pointer-events:none}
.hero-kicker{font-size:13px;letter-spacing:1px;color:rgba(255,255,255,.78);font-weight:600}
.hero-title{font-size:clamp(30px,4.6vw,46px);line-height:1.2;letter-spacing:1px;margin:6px 0 8px;font-weight:800;text-shadow:0 4px 22px rgba(0,0,0,.25)}
.hero-sub{font-size:14.5px;color:rgba(255,255,255,.82);display:flex;align-items:center;gap:8px;flex-wrap:wrap}
.hero-chips{display:flex;flex-wrap:wrap;gap:8px;margin-top:14px}
.hero-chips .chip{padding:5px 13px;font-size:13px;background:rgba(255,255,255,.13)}
.live-box{position:relative;margin-top:20px;display:flex;align-items:center;gap:14px;padding:16px 18px;border-radius:18px;background:rgba(5,18,52,.42);border:1px solid rgba(255,255,255,.16);overflow:hidden}
.live-box .live-left{flex:1;min-width:0}
.live-label{font-size:12px;letter-spacing:1.5px;color:#FFE08A;font-weight:700}
.live-course{font-size:26px;font-weight:800;line-height:1.3;margin-top:2px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.live-meta{font-size:13px;color:rgba(255,255,255,.76);margin-top:2px}
.live-right{text-align:right;flex-shrink:0}
.live-count{font-size:28px;font-weight:800;font-variant-numeric:tabular-nums;line-height:1.2;color:#fff}
.live-count-label{font-size:12px;color:rgba(255,255,255,.7);letter-spacing:1px}
.live-progress{position:absolute;left:0;right:0;bottom:0;height:4px;background:rgba(255,255,255,.1)}
.live-progress i{display:block;height:100%;width:0;background:linear-gradient(90deg,#7FE7C4,#FFE08A);border-radius:0 4px 4px 0;transition:width .6s linear}
.live-box.is-break .live-label{color:#C9F7E6}
.hero-actions{display:flex;flex-wrap:wrap;gap:10px;margin-top:18px}
.tip-bar{grid-column:1 / -1;display:flex;align-items:center;gap:10px;padding:12px 18px;border-radius:16px;background:rgba(255,255,255,.08);border:1px solid rgba(255,255,255,.14);font-size:13.5px;color:rgba(255,255,255,.9)}
.tip-bar b{color:#FFE08A;white-space:nowrap}
.hero-side{padding:20px 20px 14px;display:flex;flex-direction:column}
.side-head{display:flex;align-items:center;justify-content:space-between;margin-bottom:8px}
.side-head h3{font-size:16.5px;letter-spacing:.5px}
.today-list{flex:1;display:flex;flex-direction:column;gap:4px;max-height:330px;overflow:auto;padding-right:2px}
.today-item{display:flex;align-items:center;gap:10px;padding:8px 10px;border-radius:12px;transition:background .25s;border:1px solid transparent}
.today-item .t-time{font-variant-numeric:tabular-nums;font-size:12.5px;color:rgba(255,255,255,.72);width:82px;flex-shrink:0}
.today-item .t-course{font-weight:700;font-size:14.5px;flex:1;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
.today-item .t-state{font-size:11.5px;color:rgba(255,255,255,.62);flex-shrink:0}
.today-item.done{opacity:.5}
.today-item.now{background:rgba(255,209,102,.18);border-color:rgba(255,209,102,.5)}
.today-item.now .t-state{color:#FFE08A;font-weight:700}
.today-item.next{background:rgba(127,231,196,.13);border-color:rgba(127,231,196,.36)}
.today-item.next .t-state{color:#C9F7E6;font-weight:700}
.today-empty{padding:22px 6px;text-align:center;color:rgba(255,255,255,.68);font-size:13.5px}

/* ---------- 课表 ---------- */
.tt-card{padding:16px 16px 12px}
.tt-wrap{overflow-x:auto;border-radius:14px;-webkit-overflow-scrolling:touch}
table.tt{width:100%;border-collapse:separate;border-spacing:0;min-width:760px;font-size:13.5px}
table.tt th,table.tt td{padding:9px 8px;text-align:center;border-bottom:1px solid rgba(255,255,255,.09);vertical-align:middle}
table.tt thead th{position:sticky;top:0;background:rgba(11,30,78,.92);z-index:2;font-size:13.5px;padding:11px 8px;border-bottom:1px solid rgba(255,255,255,.2)}
table.tt thead th .d-name{display:block;font-weight:700}
table.tt thead th .d-date{display:block;font-size:11px;font-weight:500;color:rgba(255,255,255,.62);margin-top:1px}
table.tt thead th.is-today{color:#FFE08A;background:rgba(255,209,102,.2)}
table.tt thead th.is-today .d-date{color:#FFE08A}
table.tt .tt-corner{text-align:left;padding-left:14px;min-width:106px}
table.tt tbody th.tt-period{text-align:left;padding-left:14px;min-width:106px;font-weight:600;white-space:nowrap}
table.tt tbody th.tt-period .p-name{display:block;font-size:13.5px}
table.tt tbody th.tt-period .p-time{display:block;font-size:11.5px;font-weight:500;color:rgba(255,255,255,.62);font-variant-numeric:tabular-nums}
table.tt tbody th.tt-period .p-temp{display:inline-block;margin-top:3px;font-size:11px;font-weight:700;color:#FFE08A;background:rgba(255,209,102,.16);padding:1px 6px;border-radius:6px;white-space:normal}
table.tt tbody tr:hover td,table.tt tbody tr:hover th{background:rgba(255,255,255,.05)}
table.tt td.is-today{background:rgba(255,209,102,.09)}
table.tt tbody tr:hover td.is-today{background:rgba(255,209,102,.15)}
table.tt td.row-off{opacity:.52}
.cell-course{display:block;font-weight:700;font-size:14px;line-height:1.4}
.cell-tag{display:inline-block;font-size:10px;font-weight:600;color:#FFE08A;background:rgba(255,209,102,.18);border-radius:5px;padding:0 4px;margin-left:4px;vertical-align:middle;line-height:1.6}
.cell-alt{display:block;font-size:11px;color:rgba(255,255,255,.66);margin-top:2px;line-height:1.35}
.cell-orig{display:block;font-size:11.5px;color:rgba(255,255,255,.6);text-decoration:line-through;text-decoration-color:rgba(255,255,255,.45);margin-top:1px}
.cell-note{display:inline-block;font-size:11px;font-weight:700;padding:1px 7px;border-radius:6px;line-height:1.6;margin-bottom:2px;background:rgba(255,255,255,.14);color:#fff}
.cell-note.replaced{background:rgba(127,231,196,.26);color:#C9F7E6}
.cell-note.cancelled,table.tt td.row-off .cell-note{background:rgba(255,168,192,.24);color:#FFD3DF}
.cell-note.temp-cancel{background:rgba(255,255,255,.12);color:rgba(255,255,255,.8)}
.tt-legend{display:flex;flex-wrap:wrap;gap:16px;padding:10px 8px 4px;font-size:12px;color:rgba(255,255,255,.7)}
.tt-legend span{display:inline-flex;align-items:center;gap:6px}
.tt-legend i{width:10px;height:10px;border-radius:3px;display:inline-block}
.tt-legend .lg-today{background:rgba(255,209,102,.6)}
.tt-legend .lg-replaced{background:#7FE7C4}
.tt-legend .lg-cancel{background:#FFA8C0}
.tt-legend .lg-alt{background:rgba(255,255,255,.3)}

/* ---------- 作业 ---------- */
.hw-card{padding:20px 22px}
.hw-head{display:flex;align-items:center;justify-content:space-between;gap:10px;margin-bottom:12px}
.hw-label{font-size:17px;font-weight:800;display:inline-flex;align-items:center;gap:8px}
.hw-label::before{content:"";width:5px;height:18px;border-radius:3px;background:#FFD166;display:inline-block}
.hw-label.yesterday::before{background:#7FE7C4}
.hw-date{font-size:12.5px;color:rgba(255,255,255,.68)}
.hw-item{display:flex;gap:12px;padding:11px 0;border-top:1px solid rgba(255,255,255,.09)}
.hw-item:first-of-type{border-top:0;padding-top:4px}
.hw-subject{flex-shrink:0;min-width:64px;max-width:120px;align-self:flex-start;text-align:center;padding:3px 10px;border-radius:10px;background:rgba(255,255,255,.15);font-weight:700;font-size:13px;word-break:break-all}
.hw-content{flex:1;min-width:0;white-space:pre-wrap;word-break:break-word;font-size:14.5px;color:rgba(255,255,255,.95)}

/* ---------- 调课 ---------- */
.ov-day{padding:12px 0;border-top:1px solid rgba(255,255,255,.1)}
.ov-day:first-child{border-top:0;padding-top:2px}
.ov-date{display:flex;align-items:center;gap:10px;font-weight:700;margin-bottom:8px;font-size:14.5px}
.ov-date small{font-weight:500;color:rgba(255,255,255,.66);font-size:12.5px}
.ov-item{display:flex;align-items:flex-start;gap:10px;padding:7px 10px;border-radius:12px;background:rgba(255,255,255,.06);margin-top:6px}
.ov-item .ov-badge{flex-shrink:0;font-size:11.5px;font-weight:700;padding:2px 9px;border-radius:8px;background:rgba(255,209,102,.22);color:#FFE7A8;line-height:1.7;white-space:nowrap}
.ov-item .ov-badge.cancelled,.ov-item .ov-badge.temp-cancel{background:rgba(255,168,192,.22);color:#FFD3DF}
.ov-item .ov-badge.temp-time{background:rgba(127,231,196,.2);color:#C9F7E6}
.ov-item .ov-badge.note{background:rgba(255,255,255,.14);color:rgba(255,255,255,.85)}
.ov-main{flex:1;min-width:0;font-size:14px}
.ov-main b{font-weight:700}
.ov-main .ov-period{color:rgba(255,255,255,.75);margin-right:6px}
.ov-main .ov-detail{display:block;font-size:12.5px;color:rgba(255,255,255,.68);margin-top:1px}

/* ---------- 值日 ---------- */
.duty-main{display:flex;flex-direction:column;gap:14px}
.duty-title{display:flex;align-items:center;gap:10px;flex-wrap:wrap}
.duty-group{font-size:24px;font-weight:800;letter-spacing:.5px}
.duty-tasks{display:grid;grid-template-columns:repeat(auto-fill,minmax(230px,1fr));gap:10px}
.duty-task{padding:11px 13px;border-radius:14px;background:rgba(255,255,255,.07);border:1px solid rgba(255,255,255,.1)}
.duty-task .task-name{display:flex;align-items:center;gap:6px;font-weight:700;font-size:14px;margin-bottom:5px}
.duty-task .task-name small{font-weight:500;color:rgba(255,255,255,.58);font-size:11.5px}
.duty-task .task-members{display:flex;flex-wrap:wrap;gap:2px;font-size:13px;color:rgba(255,255,255,.88)}
.preview-list{display:flex;flex-direction:column;gap:8px;margin-top:8px}
.preview-item{display:flex;align-items:center;gap:10px;font-size:13.5px}
.preview-item .pv-label{width:52px;flex-shrink:0;color:rgba(255,255,255,.66);font-size:12.5px}
.preview-item .pv-group{font-weight:700}
.preview-item.is-now .pv-group{color:#FFE08A}

/* ---------- 名单 ---------- */
.people-grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(156px,1fr));gap:14px}
.person-card{position:relative;display:flex;flex-direction:column;align-items:center;text-align:center;gap:6px;padding:18px 12px 15px;border-radius:20px;background:linear-gradient(165deg,rgba(255,255,255,.14),rgba(255,255,255,.06));border:1px solid rgba(255,255,255,.16);transition:transform .18s,box-shadow .18s,background .2s,border-color .2s;overflow:hidden}
.person-card:hover{transform:translateY(-4px);background:linear-gradient(165deg,rgba(255,255,255,.2),rgba(255,255,255,.09));border-color:rgba(255,255,255,.34);box-shadow:0 14px 30px rgba(2,10,36,.36)}
.avatar{display:inline-grid;place-items:center;border-radius:50%;color:#fff;font-weight:800;flex-shrink:0;box-shadow:0 8px 18px rgba(0,0,0,.28),inset 0 0 0 2px rgba(255,255,255,.28);letter-spacing:0}
.avatar.av-lg{width:66px;height:66px;font-size:26px}
.avatar.av-md{width:52px;height:52px;font-size:21px}
.avatar.av-sm{width:34px;height:34px;font-size:14px}
.avatar.av-xl{width:104px;height:104px;font-size:42px}
.person-card .p-name{font-size:16px;font-weight:800;line-height:1.35;word-break:break-all}
.person-card .p-sub{font-size:12px;color:rgba(255,255,255,.68);line-height:1.4;min-height:17px;word-break:break-all}
.person-card .p-tags{display:flex;flex-wrap:wrap;gap:4px;justify-content:center;margin-top:2px}
.person-card .p-tags .chip{padding:1px 8px;font-size:11px}
.person-card .p-bday{position:absolute;top:9px;right:10px;font-size:15px;filter:drop-shadow(0 2px 4px rgba(0,0,0,.35))}
.teacher-card{flex-direction:row;align-items:center;text-align:left;gap:12px;padding:15px 15px}
.teacher-card .t-info{min-width:0;flex:1}
.teacher-card .p-name{display:block}
.teacher-card .p-tags{justify-content:flex-start}
.people-empty{padding:26px;text-align:center;color:rgba(255,255,255,.68);font-size:13.5px}
.subhead{display:flex;align-items:center;gap:8px;font-size:15.5px;font-weight:800;margin:22px 0 12px;letter-spacing:.5px}
.subhead:first-child{margin-top:0}
.subhead small{font-weight:500;font-size:12px;color:rgba(255,255,255,.6)}

/* ---------- 生日 / 纪念日 / 荣誉 ---------- */
.bday-banner{display:flex;align-items:center;gap:12px;padding:16px 20px;border-radius:18px;background:linear-gradient(120deg,rgba(255,209,102,.26),rgba(255,168,192,.18));border:1px solid rgba(255,209,102,.42);margin-bottom:16px;flex-wrap:wrap}
.bday-banner .bb-title{font-weight:800;font-size:16px;display:flex;align-items:center;gap:8px}
.bday-banner .bb-names{display:flex;flex-wrap:wrap;gap:6px;align-items:center}
.bday-wall{display:grid;grid-template-columns:repeat(auto-fill,minmax(230px,1fr));gap:10px}
.bday-item{display:flex;align-items:center;gap:10px;padding:9px 12px;border-radius:14px;background:rgba(255,255,255,.07);border:1px solid rgba(255,255,255,.1);transition:background .2s,transform .15s}
a.bday-item:hover{background:rgba(255,255,255,.15);transform:translateY(-1px)}
.bday-item.is-today{background:rgba(255,209,102,.18);border-color:rgba(255,209,102,.45)}
.bday-item .bd-info{flex:1;min-width:0}
.bday-item .bd-name{font-weight:700;font-size:14px;display:flex;align-items:center;gap:6px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.bday-item .bd-meta{font-size:12px;color:rgba(255,255,255,.68);white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
.bday-item .bd-days{font-size:12px;font-weight:700;color:#FFE08A;flex-shrink:0;text-align:right}
.bday-item .bd-days small{display:block;font-weight:500;color:rgba(255,255,255,.62);font-size:11px}
.col-list{display:flex;flex-direction:column;gap:10px}
.col-item{display:flex;align-items:center;gap:12px;padding:10px 12px;border-radius:14px;background:rgba(255,255,255,.07)}
.col-item .ci-icon{width:38px;height:38px;border-radius:12px;display:grid;place-items:center;background:rgba(255,255,255,.12);font-size:19px;flex-shrink:0}
.col-item .ci-main{flex:1;min-width:0}
.col-item .ci-title{font-weight:700;font-size:14.5px;line-height:1.4}
.col-item .ci-sub{font-size:12px;color:rgba(255,255,255,.66);line-height:1.45;word-break:break-word}
.col-item .ci-right{text-align:right;flex-shrink:0}
.col-item .ci-days{font-weight:800;font-size:14px;color:#FFE08A;white-space:nowrap}
.col-item .ci-date{font-size:11.5px;color:rgba(255,255,255,.62);white-space:nowrap}
.badge-wall{display:grid;grid-template-columns:repeat(auto-fill,minmax(250px,1fr));gap:12px}
.badge-card{padding:14px;border-radius:16px;background:rgba(255,255,255,.07);border:1px solid rgba(255,255,255,.11)}
.badge-card .bc-head{display:flex;align-items:center;gap:8px;font-weight:800;font-size:14.5px}
.badge-card .bc-icon{font-size:20px}
.badge-card .bc-cat{font-size:11px;font-weight:600;color:#FFE08A;background:rgba(255,209,102,.16);padding:1px 8px;border-radius:999px;margin-left:auto;white-space:nowrap}
.badge-card .bc-desc{font-size:12px;color:rgba(255,255,255,.68);margin:4px 0 8px;line-height:1.5}
.badge-card .bc-holders{display:flex;flex-wrap:wrap;gap:2px}

/* ---------- 页脚 ---------- */
.footer{margin-top:48px;padding-top:22px;padding-bottom:34px;border-top:1px solid rgba(255,255,255,.12);font-size:12.5px;color:rgba(255,255,255,.66);line-height:1.8}
.footer b{color:rgba(255,255,255,.85)}

/* ---------- 个人主页 ---------- */
.person-view{padding-top:24px}
.back-link{display:inline-flex;align-items:center;gap:6px;font-size:13.5px;color:rgba(255,255,255,.82);padding:6px 14px;border-radius:999px;background:rgba(255,255,255,.1);border:1px solid rgba(255,255,255,.18);transition:background .2s}
.back-link:hover{background:rgba(255,255,255,.2)}
.person-hero{display:flex;align-items:center;gap:22px;margin-top:16px;padding:26px 28px;flex-wrap:wrap}
.person-hero .ph-main{flex:1;min-width:220px}
.person-hero h1{font-size:clamp(28px,4vw,40px);line-height:1.25;letter-spacing:1px;font-weight:800}
.person-hero .ph-chips{display:flex;flex-wrap:wrap;gap:7px;margin-top:10px}
.person-hero .ph-quote{margin-top:10px;font-size:14px;color:rgba(255,255,255,.8)}
.person-hero .ph-actions{display:flex;flex-direction:column;gap:9px;align-items:stretch}
.stat-grid{display:grid;grid-template-columns:repeat(4,minmax(0,1fr));gap:14px;margin-top:18px}
.stat-card{padding:16px 18px;border-radius:18px;background:linear-gradient(160deg,rgba(255,255,255,.13),rgba(255,255,255,.06));border:1px solid rgba(255,255,255,.15);text-align:center}
.stat-card .st-value{font-size:26px;font-weight:800;line-height:1.25;color:#fff}
.stat-card .st-value small{font-size:13px;font-weight:600;color:rgba(255,255,255,.72);margin-left:2px}
.stat-card .st-label{font-size:12.5px;color:rgba(255,255,255,.7);margin-top:2px;letter-spacing:.5px}
.person-grid{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:18px;margin-top:18px}
.info-card h3{font-size:16.5px;font-weight:800;display:flex;align-items:center;gap:8px;margin-bottom:12px;letter-spacing:.5px}
.info-card h3 .ic-more{margin-left:auto;font-size:12px;font-weight:500;color:rgba(255,255,255,.62)}
.big-bday{display:flex;align-items:center;gap:16px;flex-wrap:wrap}
.big-bday .bb-date{font-size:30px;font-weight:800;line-height:1.2}
.big-bday .bb-sub{font-size:13px;color:rgba(255,255,255,.72)}
.kv{display:flex;gap:10px;padding:7px 0;font-size:14px;border-top:1px solid rgba(255,255,255,.08)}
.kv:first-of-type{border-top:0}
.kv .k{flex-shrink:0;width:82px;color:rgba(255,255,255,.64);font-size:13px}
.kv .v{flex:1;min-width:0;word-break:break-word}
.badge-mini-list{display:flex;flex-direction:column;gap:9px}
.badge-mini{display:flex;gap:11px;padding:10px 12px;border-radius:14px;background:rgba(255,255,255,.07);border:1px solid rgba(255,255,255,.1)}
.badge-mini .bm-icon{font-size:24px;flex-shrink:0;line-height:1.3}
.badge-mini .bm-title{font-weight:700;font-size:14.5px;display:flex;align-items:center;gap:6px;flex-wrap:wrap}
.badge-mini .bm-desc{font-size:12.5px;color:rgba(255,255,255,.7);line-height:1.5;margin-top:1px}
.seat-map{display:grid;gap:8px}
.seat-row{display:flex;align-items:center;gap:8px;flex-wrap:wrap}
.seat-row .sr-label{font-size:12px;color:rgba(255,255,255,.62);width:62px;flex-shrink:0;white-space:nowrap}
.seat-tag{display:inline-flex;align-items:center;gap:5px;padding:4px 11px;border-radius:999px;background:rgba(255,255,255,.11);font-size:13px;font-weight:600;transition:background .2s}
a.seat-tag:hover{background:rgba(255,255,255,.25)}
.seat-tag.me{background:rgba(255,209,102,.26);color:#FFE7A8;border:1px solid rgba(255,209,102,.5)}
.person-empty{font-size:13.5px;color:rgba(255,255,255,.66);padding:6px 0}

/* ---------- 传旨弹窗 ---------- */
.modal-mask{position:fixed;inset:0;z-index:100;display:flex;align-items:center;justify-content:center;padding:18px;background:rgba(3,10,30,.66);backdrop-filter:blur(8px);-webkit-backdrop-filter:blur(8px)}
.modal{width:min(640px,100%);max-height:calc(100vh - 36px);overflow:auto;border-radius:24px;background:linear-gradient(170deg,#17408f 0%,#0c2357 70%,#0a1c47 100%);border:1px solid rgba(255,255,255,.22);box-shadow:0 30px 80px rgba(0,0,0,.55);padding:24px 24px 20px;color:#fff}
.modal-head{display:flex;align-items:center;justify-content:space-between;margin-bottom:6px}
.modal-head h3{font-size:20px;font-weight:800;letter-spacing:.5px}
.icon-btn{width:34px;height:34px;border-radius:50%;border:1px solid rgba(255,255,255,.22);background:rgba(255,255,255,.1);color:#fff;font-size:15px;line-height:1;display:grid;place-items:center}
.icon-btn:hover{background:rgba(255,255,255,.22)}
.modal-sub{font-size:13px;color:rgba(255,255,255,.72);margin-bottom:12px;line-height:1.6}
.mode-note{padding:11px 14px;border-radius:14px;background:rgba(255,209,102,.16);border:1px solid rgba(255,209,102,.4);font-size:13px;line-height:1.65;margin-bottom:12px;word-break:break-word}
.mode-note b{color:#FFE08A}
.mode-note .online-addr{display:inline-block;font-family:ui-monospace,Consolas,monospace;font-weight:700;color:#fff;background:rgba(255,255,255,.14);padding:1px 8px;border-radius:6px;user-select:all;word-break:break-all}
.field{margin-top:14px}
.field>label{display:flex;align-items:center;gap:6px;font-size:13.5px;font-weight:700;margin-bottom:6px;letter-spacing:.3px}
.field .req{color:#FFD166}
.field .hint{font-size:12px;color:rgba(255,255,255,.66);margin-top:5px;line-height:1.55}
.field input[type=text],.field textarea{width:100%;padding:10px 13px;border-radius:12px;border:1px solid rgba(255,255,255,.26);background:rgba(5,16,46,.5);color:#fff;outline:none;transition:border-color .2s,box-shadow .2s;font-size:14.5px}
.field input[type=text]::placeholder,.field textarea::placeholder{color:rgba(255,255,255,.45)}
.field input[type=text]:focus,.field textarea:focus{border-color:#FFD166;box-shadow:0 0 0 3px rgba(255,209,102,.2)}
.field input[readonly]{opacity:.82;border-style:dashed}
.field textarea{resize:vertical;min-height:96px;line-height:1.6}
.pick-tools{display:flex;gap:8px;align-items:center;margin-bottom:8px}
.pick-tools input{flex:1;padding:7px 12px !important;font-size:13px !important;border-radius:999px !important}
.mini-btn{flex-shrink:0;padding:5px 11px;border-radius:999px;border:1px solid rgba(255,255,255,.26);background:rgba(255,255,255,.1);color:#fff;font-size:12px;font-weight:600}
.mini-btn:hover{background:rgba(255,255,255,.22)}
.pick-grid{display:flex;flex-wrap:wrap;gap:6px;max-height:158px;overflow:auto;padding:9px;border-radius:14px;background:rgba(5,16,46,.4);border:1px solid rgba(255,255,255,.14)}
.pick-item{display:inline-flex;align-items:center;gap:5px;padding:4px 10px;border-radius:999px;background:rgba(255,255,255,.08);border:1px solid rgba(255,255,255,.16);font-size:12.5px;cursor:pointer;user-select:none;transition:background .15s,border-color .15s,color .15s;color:#fff}
.pick-item:hover{background:rgba(255,255,255,.16)}
.pick-item input{accent-color:#FFD166;width:13px;height:13px;margin:0;cursor:pointer}
.pick-item.is-picked{background:rgba(255,209,102,.26);border-color:rgba(255,209,102,.7);color:#FFE7A8;font-weight:700}
.pick-item.is-teacher{background:rgba(127,231,196,.12);border-color:rgba(127,231,196,.32)}
.pick-item.is-teacher.is-picked{background:rgba(127,231,196,.3);border-color:rgba(127,231,196,.75);color:#E3FFF5}
.pick-item .pi-role{font-size:10.5px;opacity:.7}
.picked-summary{font-size:12.5px;color:rgba(255,255,255,.78);margin-top:7px;line-height:1.6;word-break:break-word}
.template-row{display:flex;flex-wrap:wrap;gap:6px;margin-bottom:8px}
.template-chip{padding:4px 11px;border-radius:999px;border:1px solid rgba(255,255,255,.24);background:rgba(255,255,255,.08);color:#fff;font-size:12px;transition:background .2s}
.template-chip:hover{background:rgba(255,255,255,.2)}
.modal-foot{display:flex;align-items:center;justify-content:flex-end;gap:9px;margin-top:18px;flex-wrap:wrap}
.modal-foot .hint{flex:1;min-width:160px;font-size:12.5px;color:rgba(255,255,255,.74);line-height:1.5}
.modal-foot .hint.ok{color:#C9F7E6}
.modal-foot .hint.err{color:#FFD3DF;font-weight:600}
.toast{position:fixed;left:50%;bottom:34px;transform:translateX(-50%);z-index:200;padding:11px 22px;border-radius:999px;background:rgba(8,22,58,.94);border:1px solid rgba(255,255,255,.26);color:#fff;font-size:14px;font-weight:600;box-shadow:0 16px 40px rgba(0,0,0,.45);max-width:calc(100vw - 32px);text-align:center}
.toast.ok{border-color:rgba(127,231,196,.6);background:rgba(10,52,66,.95)}

/* ---------- 响应式 ---------- */
@media (max-width:980px){
  .hero{grid-template-columns:1fr}
  .g-3,.g-4{grid-template-columns:repeat(2,minmax(0,1fr))}
  .stat-grid{grid-template-columns:repeat(2,minmax(0,1fr))}
  .navlinks{justify-content:flex-start}
}
@media (max-width:760px){
  .wrap{padding-left:15px;padding-right:15px}
  .bar{height:58px;gap:8px}
  .brand-text small{display:none}
  .clock{display:none}
  .navlinks{order:3;display:none}
  .top-right{margin-left:auto}
  .card{padding:17px;border-radius:18px}
  .hero-main{padding:20px 18px 18px}
  .live-course{font-size:21px;white-space:normal;line-height:1.35}
  .live-count{font-size:23px}
  .sec{margin-top:30px}
  .sec-head h2{font-size:20px}
  .g-2,.g-3,.g-4,.person-grid{grid-template-columns:1fr}
  .people-grid{grid-template-columns:repeat(auto-fill,minmax(132px,1fr));gap:10px}
  .stat-grid{grid-template-columns:repeat(2,minmax(0,1fr));gap:10px}
  .person-hero{padding:20px 18px;gap:16px}
  .avatar.av-xl{width:78px;height:78px;font-size:32px}
  .avatar.av-lg{width:56px;height:56px;font-size:22px}
  .person-hero .ph-actions{flex-direction:row;flex-wrap:wrap;width:100%}
  .person-hero .ph-actions .btn{flex:1}
  .duty-tasks{grid-template-columns:1fr}
  .modal{padding:19px 16px 16px;border-radius:20px}
  .tt-card{padding:10px 8px 8px}
  .bday-wall{grid-template-columns:1fr}
  .badge-wall{grid-template-columns:1fr}
  .hw-card{padding:16px}
}
@media (prefers-reduced-motion:reduce){
  *{transition:none !important;animation:none !important;scroll-behavior:auto !important}
}
""";
}
