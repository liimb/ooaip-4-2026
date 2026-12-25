import {drawWorld} from './arena.js'
const $=s=>document.querySelector(s)
const esc=s=>String(s??'').replace(/[<>"'&]/g,k=>`&#${k.charCodeAt(0)};`)
const short=id=>id?.slice(0,8)??'—'
const date=t=>new Date(t).toLocaleString('ru-RU',{day:'2-digit',month:'short',hour:'2-digit',minute:'2-digit',second:'2-digit'})
const clock=s=>[Math.floor(s/3600),Math.floor(s/60)%60,Math.floor(s)%60].map(n=>String(n).padStart(2,'0')).join(':')
const delta=n=>`<b class="${n<0?'red':'mint'}">${n>0?'+':''}${n}</b>`
const btn=(a,t,cls='',off=false)=>`<button data-a="${esc(a)}" class="${cls}" ${off?'disabled':''}>${t}</button>`
const empty=t=>`<p class="empty">${t}</p>`
const panel=(title,body,aside='')=>`<section><div class="row"><h3>${title}</h3>${aside}</div>${body}</section>`
const stat=(key,v,h='')=>`<section class="stat"><small>${key}</small><strong>${v}</strong>${h}</section>`
const table=(head,rows)=>rows.length?`<div class="scroll"><table><thead><tr>${head.map(k=>`<th>${k}</th>`).join('')}</tr></thead><tbody>${rows.map(r=>`<tr>${r.map(c=>`<td>${c}</td>`).join('')}</tr>`).join('')}</tbody></table></div>`:empty('Пока нет записей')
const logo='<div class="brand"><svg><use href="#logo"/></svg>Space<span>Battle</span></div>'
const roles=['Игрок','Модератор','Администратор']
const reasons=['Флот уничтожен','По запросу','Лимит времени','Прерван','Техническая ошибка','Игрок вышел','Соединение потеряно','Лимит записи']
const kind=k=>['Дуэль','Тренировка','По приглашению'][k]??'Песочница'
const pages={
    home:['Обзор','M3 3h7v7H3z M14 3h7v7h-7z M3 14h7v7H3z M14 14h7v7h-7z'],
    server:['Сервер','M3 4h18v6H3z M3 14h18v6H3z M6 7h1M6 17h1'],
    queue:['Поиск игры','M17 10a7 7 0 1 1-14 0 7 7 0 1 1 14 0M15 15l6 6'],
    lobby:['Лобби','M13 8a4 4 0 1 1-8 0 4 4 0 1 1 8 0M2 21a7 7 0 0 1 14 0M19 6v8M15 10h8'],
    arena:['Арена','M12 2l10 19-10-5-10 5zM12 16V9'],
    ratings:['Рейтинг','M7 3h10v6a5 5 0 0 1-10 0zM7 5H3q0 7 5 7M17 5h4q0 7-5 7M12 14v6M7 21h10'],
    history:['История матчей','M3 12a9 9 0 1 0 2-6L3 8M3 3v5h5M12 7v5l4 2'],
    replay:['Реплеи','M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0M10 8l6 4-6 4z'],
    rules:['Конфигурация','M3 6h6m4 0h8M3 18h10m4 0h4M9 3h4v6H9zM13 15h4v6h-4z'],
    account:['Аккаунт','M16 7a4 4 0 1 1-8 0 4 4 0 1 1 8 0M4 21a8 7 0 0 1 16 0']
}
let login=JSON.parse(sessionStorage.getItem('pilot')||'null'), page='',rules,data,role,up,world,selected,player,playback,epoch=0,offset=0
let notice,mode='login',lastMatch,change=0,traffic=false,resetToken=new URLSearchParams(location.hash.slice(1)).get('token')
if(resetToken){history.replaceState(null,'','/');mode='password/reset';login=null}
const me=()=>login.user.id
const admin=()=>role===2
function toast(message){
    clearTimeout(notice)
    $('#toast').textContent=message
    $('#toast').hidden=false
    notice=setTimeout(()=>$('#toast').hidden=true,4200)
}
function out(){
    sessionStorage.removeItem('pilot')
    location.replace('/')
}
async function api(url,body,method=body?'POST':'GET'){
    const headers={}
    if(login)headers.Authorization='Bearer '+login.token
    if(body)headers['Content-Type']='application/json'
    const res=await fetch(url,{headers,method,body:JSON.stringify(body),cache:'no-store',signal:AbortSignal.timeout(url.endsWith('/wait')?300000:20000)})
    const value=await res.json().catch(()=>null)
    if(!res.ok){
        if(res.status===401 && login && url!='/account/delete')out()
        const text={401:'Проверьте почту и пароль',403:'Недостаточно прав для этой операции',404:'Запись не найдена',429:'Слишком много запросов. Повторите позже.',503:'Сервер временно недоступен'}
        throw Object.assign(new Error(text[res.status]||value?.message||`Ошибка HTTP ${res.status}`),{status:res.status})
    }
    return value
}
function error(e){toast(e.name==='TypeError'?'Проверьте соединение с сервером':e.message);console.error(e)}
function auth(){
    const labels={login:'Войти',register:'Создать аккаунт','password/request':'Получить ссылку','password/reset':'Сменить пароль'}
    const reset=mode.startsWith('password')
    $('#root').innerHTML=`<div class="welcome"><div class="cover">${logo}<div><small>ОРБИТАЛЬНАЯ СТАНЦИЯ &nbsp; / &nbsp; 01</small><h1>Центр управления<br>полётами</h1><p>Дуэли, тренировки и телеметрия игрового сервера</p></div></div>
    <div class="enter"><form id="auth"><small>SPACEBATTLE &nbsp; / &nbsp; ДОСТУП</small><h2>${reset?'Восстановление пароля':mode==='login'?'Вход в систему':'Регистрация'}</h2>
    ${reset?'':`<div class="tabs">${btn('auth:login','Вход',mode==='login'?'active':'')}${btn('auth:register','Регистрация',mode==='register'?'active':'')}</div>`}
    ${mode!=='password/reset'?'<label>Электронная почта<input type="email" name="email" autocomplete="username" placeholder="pilot@example.com" required></label>':`<label>Код из письма<input name="token" value="${esc(resetToken)}" required></label>`}
    ${mode!=='password/request'?`<label>Пароль<input type="password" name="password" minlength="12" maxlength="256" placeholder="От 12 символов" autocomplete="${mode==='login'?'current':'new'}-password" required></label>`:''}
    <button class="primary wide">${labels[mode]} &nbsp; →</button>
    ${reset?btn('auth:login','Вернуться ко входу','link'):btn('auth:password/request','Забыли пароль?','link')}
    ${mode==='password/request'?btn('auth:password/reset','Есть код','link'):''}</form></div></div>`
}
const allowedPage=name=>admin()||!['server','rules'].includes(name)
function shell(){
    $('#root').innerHTML=`<div class="shell"><aside>${logo}<nav>${Object.entries(pages).filter(([name])=>allowedPage(name)).map(([k,[label,path]])=>btn('go:'+k,`<svg viewBox="0 0 24 24"><path d="${path}"/></svg>${label}`)).join('')}</nav>
    <div class="profile"><b>${esc(login.user.email)}</b><p>${roles[role]}</p>${btn('logout','Выйти','link')}</div></aside>
    <main><header><h2 id="title"></h2><div class="row"><span class="live" id="live"></span>${btn('go:account',esc(login.user.email[0].toUpperCase()),'avatar')}</div></header>
    <p id="warning" class="red" role="alert" hidden>Не удалось сохранить результат. Сервер повторяет запись. Проверьте доступ к хранилищу.</p><div id="body"></div></main></div>`
}
const show=html=>$('#body').innerHTML=html
async function go(name){
    if(!allowedPage(name))name='home'
    epoch++
    const rev=epoch
    playback=null;world=null;player=null;page=name
    $('#modal').close()
    $('#title').textContent=pages[name][0]
    document.querySelectorAll('nav button').forEach(b=>b.classList.toggle('active',b.dataset.a==='go:'+name))
    show(empty('Загрузка…'))
    if(['home','server','queue','arena','lobby'].includes(page)){livePage();return}
    if(page==='rules'){show(config());return}
    const html=await ({ratings,history:matches,replay:replays,account})[page]()
    if(epoch===rev)show(html)
}
function config(){
    const group=(title,obj)=>panel(title,Object.entries(obj).map(([k,v])=>`<div class="line"><code>${esc(k)}</code><b>${typeof v==='boolean'?(v?'Вкл':'Выкл'):v}</b></div>`).join(''))
    return `<div class="grid">${group('Потоки и планировщик',{...rules.workers,...Object.fromEntries(Object.entries(rules.games).map(([k,v])=>['game.'+k,v]))})}
    ${group('Механика боя',rules.gameplay)}${group('Подбор соперников',rules.matchmaking)}
    ${group('Сервер, рейтинг и архив',Object.fromEntries(Object.entries(rules).filter(([,v])=>typeof v!=='object')))}</div>`
}
function flow(){
    return `<div class="flow ${traffic?'traffic':''}">${['HTTP Endpoint','Dispatcher','Worker','GameScheduler','Game','GameScope'].map(t=>`<code>${t}</code>`).join('<i>→</i>')}</div>`
}
function workers(full){
    return `<div class="grid workers">${data.workers.map(w=>{
        const load=w.pendingCount+w.scheduled
        const jobs=data.games.filter(g=>g.workerId===w.id)
        return panel(`Worker ${w.id}`,`<div class="line"><span>Входящая очередь</span><code>${w.pendingCount} / ${rules.workers.queueCapacity}</code></div>
        <progress value="${w.pendingCount}" max="${rules.workers.queueCapacity}"></progress>
        <div class="line"><span>У планировщика</span><code>${w.scheduled}</code></div>
        <div class="line"><span>Обработано входящих команд</span><code>${w.processed}</code></div>
        ${full?jobs.map(g=>`<div class="job"><div class="row"><b>${kind(g.kind)} · ${short(g.id)}</b><code>${g.state}</code></div>
        <div class="line">Очередь игры <code>${g.pendingCount} / ${rules.games.queueCapacity}</code></div>
        <progress value="${g.pendingCount}" max="${rules.games.queueCapacity}"></progress>
        <div class="line">Пик очереди <code>${g.peak}</code></div>
        <div class="line">Доставлено / обработано <code>${g.delivered} / ${g.processed}</code></div>
        <div class="tools">${g.id?btn('watch:'+g.id,'Открыть'):'Чужой мир'}${admin()?data.workers.filter(v=>v.id!==w.id).map(v=>btn('move:'+g.id+':'+v.id,'→ Worker '+v.id)).join(''):''}</div></div>`).join('')||empty('Нет назначенных игр'):''}`,
        `<span class="tag ${load?'mint':''}">Игр · ${w.games}</span>`)
    }).join('')}</div>`
}
function events(id){
    const rows=data.events.filter(e=>!id||id===e.gameId).slice(0,10)
    return panel('Журнал операций',rows.length?rows.map(e=>`<div class="line event"><code>${new Date(e.at).toLocaleTimeString('ru-RU')}</code><b>${esc(e.operation)}</b><span>W${e.worker} · такт ${e.tick}</span><code class="${e.error?'red':'mint'}">${esc(e.error)||short(e.gameId)}</code></div>`).join(''):empty('Здесь появятся действия в доступных вам мирах'),'<small>БЕЗ ТАКТОВ</small>')
}
function livePage(){
    const s=data.search,q=s.status,m=q.match?.match
    const action=q.state===2?btn('go:arena','К матчу  →','primary'):q.state===3?btn('go:lobby','Моё лобби →','primary'):btn('go:queue',q.state===1?'Идёт поиск…':'Найти игру  →','primary')
    if(page==='lobby'){lobbyPage(s,action);return}
    if(page==='home'&&!admin()){
        const state=['Выберите режим игры','Ищем соперника','Матч начался','Ожидаем второго игрока'][q.state]
        const key=q.state+'-'+(m?.id||'')
        if($('#pilotHome')?.dataset.key===key)return
        show(`<div id="pilotHome" class="hero" data-key="${key}"><small>SPACEBATTLE</small><h1>${state}</h1>
        <p>${m?kind(m.kind):'Дуэли, тренировки и игра с друзьями'}</p><div class="tools">${action}${!q.state?btn('go:lobby','Играть по коду'):''}</div></div>
        <div class="grid">`+
        panel('Мои матчи','<p>Итоги боёв, изменения рейтинга и история действий.</p>'+btn('go:history','Открыть историю'))+
        panel('Реплеи','<p>Посмотрите бой заново или разберите его по шагам.</p>'+btn('go:replay','Смотреть записи'))+'</div>')
        return
    }
    if(admin()&&(page==='home'||page==='server')){
        const full=page==='server'
        const stats=`<div class="stats">${stat('Активные матчи',s.matches)}${stat('Игроки в бою',s.players)}${stat('В поиске',s.waiting,'<small>Открыто лобби · '+s.lobbyCount+'</small>')}${stat('Потоки',data.workers.length)}</div>`
        show((full?'':`<div class="hero"><small>SPACEBATTLE &nbsp; / &nbsp; ${esc(short(me()))}</small><h1>${q.state===2?'Матч начался':'Готовы к вылету?'}</h1>
        <p>Рейтинговые дуэли и тренировки с ботом</p><div class="tools">${action}${!q.state?btn('go:lobby','Играть по коду'):''}</div></div>`)+stats+
        `<div class="row"><h3>${full?'Маршрутизация команд':'Рабочие потоки'}</h3>${full?`<code>Квант ${rules.games.quantumMilliseconds} мс · до ${rules.games.maxCommandsPerQuantum} команд</code>`:btn('go:server','Все очереди →','link')}</div>`+
        (full?flow():'')+workers(full)+events()+(full?`<div class="grid">`+
        panel('Хранилище результатов',`<div class="line">Сохранено матчей <b>${data.storage.savedCount}</b></div>
        <div class="line">Ожидают записи <b>${data.storage.pendingCount}</b></div>
        <div class="line">История команд <b>${rules.recordHistory?'Вкл':'Выкл'}</b></div>
        <div class="line">Реплеи <b>${rules.recordReplays?'Вкл':'Выкл'}</b></div>`)+
        panel('Жизненный цикл',`<p>Сервер работает ${clock(up)}. Мягкая остановка через Ctrl+C. Сохранение миров при остановке ${rules.saveOnSoftStop?'включено':'выключено'}, восстановление при запуске ${rules.restoreOnStart?'включено':'выключено'}.</p>`)+`</div>`:''))
    }
    if(page==='queue'){
        if(s.lobby){show(panel('Ожидание в лобби',action));return}
        const r=rules.matchmaking
        if(m){show(panel('Соперник найден',`<p>${kind(m.kind)} · ${short(m.id)}</p>${action}`));return}
        if(q.state===1){
            show(`<section class="search"><div class="radar"></div><small>ПОДБОР СОПЕРНИКА</small><h1>${clock(s.elapsed/1000)}</h1>
            <p>Ваш рейтинг ${s.rating} · диапазон ${s.lower}–${s.upper}</p><p>${r.allowDuelBots?'До подключения бота '+clock(Math.max(0,r.botWaitMilliseconds-s.elapsed)/1000):'Только реальные игроки'}</p>
            ${q.error?'<p class="red">Не удалось создать матч. Сервер повторит попытку.</p>':''}${btn('cancel:'+q.searchId,'Отменить поиск')}</section>`)
            return
        }
        show(`<div class="hero"><small>MATCHMAKING</small><h1>Выберите режим</h1><p>В поиске сейчас · ${s.waiting}</p></div><div class="grid">`+
        panel('Рейтинговая дуэль',`<p>Начальный диапазон ±${r.initialRatingRange} Elo. Каждые ${r.expansionIntervalMilliseconds/1000} с он растёт на ${r.ratingRangeStep} до ±${r.maxRatingRange}. ${r.allowDuelBots?`Через ${r.botWaitMilliseconds/1000} с возможен бой с ботом без изменения Elo.`:''}</p>${btn('join:0','Искать соперника','primary',!r.duelEnabled)}`)+
        panel('Тренировка',`<p>Сразу против бота. Рейтинг не меняется. Бот стреляет с первого такта. Будьте готовы маневрировать или стрелять клавишей пробела.</p>${btn('join:1','Начать тренировку','primary',!r.trainingEnabled)}`)+'</div>')
    }
    if(page==='arena'&&!$('#field')){
        if(!selected)selected=m?.id
        if(!selected){show(panel('Нет открытого матча',`<p>Найдите соперника или начните тренировку.</p>${action}`));return}
        show(`<div class="row"><h3>Мир · ${short(selected)}</h3><div id="tick"></div></div><div id="customRules" hidden></div>
        <section class="field"><canvas id="field"></canvas><div id="hud"></div></section>
        <div class="tools controls">${[['Counterclockwise','↶ Влево · A'],['StopRotation','Стоп вращения · S'],['Clockwise','Вправо ↷ · D'],['EngineOn','Тяга · W'],['EngineOff','Стоп · X'],['Shoot','Выстрел · Пробел']].map(([k,t])=>btn('cmd:'+k,t,k==='Shoot'?'primary':'')).join('')}${selected===m?.id?btn('leave','Покинуть матч','danger'):''}</div>
        <div id="objects"></div><div id="advanced"></div><div id="log"></div>`)
    }
    if(admin()&&page==='arena'&&$('#log'))$('#log').innerHTML=events(selected)
}
function details(state){
    return table(['Объект','ID','X / Y','Курс','Топливо','Ракеты','Двигатель'],state.objects.map(o=>[esc(o.kind),short(o.id),`${o.x} / ${o.y}`,o.direction*45+'°',o.fuel,o.rockets,o.engine?'Вкл':'Выкл']))
}
function shipList(){
    return world.objects.filter(o=>['Ship','Tanker'].includes(o.kind)&&(admin()||o.owner===me()))
}
function paint(){
    const ships=shipList()
    if(!ships.some(o=>o.id===player))player=(ships.find(o=>o.owner===me())||ships[0])?.id
    const worker=data.games?.find(g=>g.id===selected)?.workerId
    const custom=world.match?.settings
    $('#tick').textContent=`${admin()?'Worker '+(worker??'—')+' · ':''}Такт ${world.tick}${custom?' / '+custom.durationTicks:''}`
    if(custom&&$('#customRules').hidden){$('#customRules').hidden=false;$('#customRules').innerHTML=lobbySummary(custom)}
    drawWorld($('#field'),world,me())
    $('#hud').innerHTML=world.objects.filter(o=>o.kind==='Ship').sort((a,b)=>a.x-b.x).map(o=>`<span class="${o.owner===me()?'mint':'red'}">${o.owner===me()?'Вы':short(o.id)} · Топливо ${o.fuel} · Ракеты ${o.rockets}</span>`).join('')
    $('#objects').innerHTML=panel('Объекты мира',details(world))
    const key=world.objects.filter(o=>o.kind==='Ship'||o.kind==='Tanker').map(o=>o.id).join()+role
    if($('#advanced').dataset.key===key)return
    $('#advanced').dataset.key=key
    const choices=ships.map(o=>`<option value="${o.id}" ${player===o.id?'selected':''}>${o.kind} ${short(o.id)}</option>`).join('')
    $('#advanced').innerHTML=`<div class="tools"><label>Управление<select id="ship">${choices}</select></label>
    ${admin()&&!world.match?btn('cmd:Tick','Следующий такт'):''}
    ${admin()?btn('cmd:Refuel','Заправить'):''}
    ${admin()||ships.some(o=>o.kind==='Tanker')?`<label>Единицы топлива<input type="number" min="1" value="10" id="amount"></label><label>Получатель<select id="target">${choices}</select></label>${btn('cmd:TransferFuel','Передать топливо')}`:''}</div>
    ${admin()?`<details><summary>Администратор · добавить объект</summary><form id="spawn" class="tools"><select name="kind">${['Ship','Tanker','Bonus','Meteor','Rocket'].map(k=>`<option>${k}</option>`).join('')}</select>
    <label>X<input type="number" name="x" required value="3"></label><label>Y<input type="number" name="y" required value="0"></label><button>Добавить</button></form></details>`:''}`
    if(admin())$('#advanced').insertAdjacentHTML('beforeend',`<details><summary>Проверка прав · GameCommandAccess</summary><p>Разрешён ли выстрел от вашего имени? Проверка не расходует ракеты.</p><div class="tools">${world.objects.filter(o=>o.kind==='Ship').map(o=>btn('access:'+o.id,(o.owner===me()?'Ваш корабль ':'Корабль ')+short(o.id))).join('')}</div><p id="decision"></p></details>`)
    $('#ship').onchange=e=>player=e.target.value
}
async function send(operation,extra={}){
    if(!world||world.finished)return
    const args={operation,...extra}
    if(!['Tick','Finish','Spawn'].includes(operation)){
        if(!player)return toast('Выберите доступный корабль')
        args.objectId=player
    }
    if(['Refuel','TransferFuel'].includes(operation))args.amount=Number($('#amount').value)
    if(operation==='TransferFuel')args.targetId=$('#target').value
    await api('/commands',{gameId:world.gameId,command:'World',arguments:args})
    document.querySelector('.controls')?.animate([{opacity:.55},{opacity:1}],220)
}
const myRating=r=>r.firstRating.playerId===me()?r.firstRating:r.secondRating
const outcome=r=>!r.winnerId?'Без победителя':r.winnerId===me()?'Победа':r.loserId===me()?'Поражение':'Победил '+short(r.winnerId)
const historyFor=id=>api(`/players/${id}/matches`)
async function ratings(){
    const limit=Math.min(20,rules.leaderboardPageLimit)
    const [board,all]=await Promise.all([api(`/ratings?offset=${offset}&limit=${limit}`),historyFor(me())])
    const list=all.sort((a,b)=>Date.parse(a.endedAt)-Date.parse(b.endedAt))
    const elo=[rules.initialRating,...list.map(r=>myRating(r).after)]
    const min=Math.min(...elo),max=Math.max(...elo)
    const points=elo.map((v,i)=>`${i*600/(elo.length-1||1)},${max===min?48:86-(v-min)*76/(max-min)}`).join(' ')
    return `<div class="stats">${stat('Мой Elo',elo.at(-1))}${stat('Матчи',all.length)}${stat('Победы',all.filter(r=>r.winnerId===me()).length)}${stat('Поражения',all.filter(r=>r.loserId===me()).length)}</div>`+
    panel('Динамика Elo',`<svg class="graph" viewBox="0 0 600 96" preserveAspectRatio="none"><polyline points="${points}" fill="none" stroke="#61e2cd" stroke-width="2"/></svg><div class="line">Старт ${elo[0]} · минимум ${min} · максимум ${max}</div>`,`<code>K = ${rules.ratingK}</code>`)+
    panel('Таблица лидеров',table(['Место','Игрок','Рейтинг','Изменение',''],board.players.map(p=>['#'+p.position,p.playerId===me()?'Вы':p.playerId,p.rating,delta(p.rating-p.initialRating),btn('profile:'+p.playerId,'Матчи')]))+
    `<div class="tools">${btn('offset:'+Math.max(0,offset-limit),'←','',!offset)} ${offset} / ${board.total} ${btn('offset:'+(offset+limit),'→','',offset+limit>=board.total)}</div>`)
}
async function matches(id=me()){
    const all=await historyFor(id)
    return panel('Матчи · '+short(id),table(['Завершение','Режим','Итог','Elo',''],all.sort((a,b)=>Date.parse(b.endedAt)-Date.parse(a.endedAt)).map(r=>{
        const p=r.firstRating.playerId===id?r.firstRating:r.secondRating
        return [date(r.endedAt),r.match.settings?esc(r.match.settings.name):kind(r.match.kind),outcome(r),delta(p.after-p.before),btn('result:'+r.matchId,'Подробнее')]
    })))
}
function modal(html){
    $('#modal').innerHTML=`<div class="row"><small>SPACEBATTLE</small>${btn('close','Закрыть ×')}</div>`+html
    $('#modal').showModal()
}
const commandsTable=commands=>table(['№','Такт','Секунды','Команда','Объект','Статус'],commands.map(c=>[c.sequence,c.tick,(c.elapsedTicks/1e7).toFixed(2),
    `<details class="order"><summary>${esc(c.order.operation)}</summary><pre>${esc(JSON.stringify(c.order,null,2))}</pre></details>`,
    short(c.order.objectId),esc(c.error)||'OK']))
async function result(id){
    const r=await api('/matches/'+id)
    const exists=(await api('/replays')).some(m=>m.matchId===id)
    const body=panel(outcome(r),`<p>${kind(r.match.kind)} · ${reasons[r.reason]} · ${r.match.isRanked?'Рейтинговый':'Без рейтинга'}</p><p>${date(r.startedAt)} → ${date(r.endedAt)}</p>`+
    table(['Участник','До','После','Elo'],[r.firstRating,r.secondRating].map(p=>[p.playerId===me()?'Вы':r.match.second.id===p.playerId&&r.match.second.isBot?'Бот':p.playerId,p.before,p.after,delta(p.after-p.before)]))+
    `<div class="tools">${exists?btn('play:'+id,'▶ Реплей','primary'):''}${btn('commands:'+id,'История команд')}${btn('go:queue','Новая игра')}</div>`)
    modal(body+(r.match.settings?lobbySummary(r.match.settings):'')+panel('Начальное состояние',details(r.initial))+panel('Итоговое состояние',details(r.final)))
}
async function replays(){
    const list=await api('/replays')
    return panel('Архив записей',table(['Матч','Режим','Дата','Команды','Версия',''],list.sort((a,b)=>Date.parse(b.endedAt)-Date.parse(a.endedAt)).map(m=>[
        btn('result:'+m.matchId,short(m.matchId),'link'),kind(m.kind),date(m.endedAt),m.commands,'v'+m.version,
        `<div class="tools">${btn('play:'+m.matchId,'▶ Смотреть','primary')}${btn('verify:'+m.matchId,'Проверить')}${btn('delete:'+m.matchId,'Удалить','danger')}</div>`])))
}
async function play(id){
    $('#modal').close()
    const rev=++epoch
    page='replay';playback=null
    $('#title').textContent='Реплей · '+short(id)
    document.querySelectorAll('nav button').forEach(b=>b.classList.toggle('active',b.dataset.a==='go:replay'))
    show(empty('Проверяем команды и итоговое состояние…'))
    const replay=await api('/replays/'+id)
    const frames=await api(`/console/frames/${id}?offset=0`)
    if(rev!==epoch)return
    playback={id,replay,frames,start:0,index:0,running:false,request:0}
    show(`<div class="row"><b class="mint">✓ Итог и целостность проверены</b>${btn('go:replay','Все записи')}</div>
    <section class="field"><canvas id="screen"></canvas><div id="position"></div></section>
    <input id="seek" aria-label="Номер команды" type="range" min="0" max="${replay.commands.length}" value="0">
    <div class="tools">${btn('step:-1','◀ Назад')}<button data-a="toggle" class="primary" id="toggle">▶ Пуск</button>${btn('step:1','Вперёд ▶')}
    <select id="speed" aria-label="Скорость">${[.1,.25,.5,1,2,4].map(v=>`<option value="${v}" ${v===1?'selected':''}>×${v}</option>`).join('')}</select>
    ${btn('result:'+id,'Итог матча')}</div><div id="records"></div>`)
    $('#seek').onchange=e=>seek(+e.target.value).catch(error)
    await seek(0)
}
async function seek(i,run=false){
    const p=playback
    const seq=++p.request
    const {commands,result}=p.replay
    i=Math.max(0,Math.min(commands.length,i))
    if(i&&(i<=p.start||i>p.start+p.frames.length)){
        const start=i-1
        const frames=await api(`/console/frames/${p.id}?offset=${start}`)
        if(playback!==p||seq!==p.request)return
        p.frames=frames;p.start=start
    }
    const state=i?p.frames[i-1-p.start]:result.initial
    p.index=i;p.running=run&&i<commands.length
    $('#toggle').textContent=p.running?'Ⅱ Пауза':'▶ Пуск'
    $('#seek').value=i
    $('#position').textContent=`Команда ${i} / ${commands.length} · Такт ${state.tick} · ${i===commands.length?outcome(result):''}`
    drawWorld($('#screen'),state,me())
    $('#records').innerHTML=panel('Выполненные команды',commandsTable(commands.slice(Math.max(0,i-6),i).reverse()))+details(state)
    if(p.running){
        const wait=(commands[i].elapsedTicks-(commands[i-1]?.elapsedTicks||0))/10000/Number($('#speed').value)
        setTimeout(()=>{if(playback===p&&p.request===seq)seek(i+1,true).catch(error)},wait)
    }
}
async function account(){
    const sessions=await api('/account/sessions',{})
    return panel(esc(login.user.email),`<p>${roles[role]} · <code>${me()}</code></p>${btn('logout','Выйти из аккаунта')}`)+
    panel('Сеансы',table(['Начало','Истекает','Состояние',''],sessions.map(s=>[date(s.createdAt),date(s.expiresAt),s.revoked?'Закрыт':s.id===login.session.id?'Текущий':'Активен',s.revoked?'':btn('revoke:'+s.id,'Завершить')]))+btn('all','Выйти на всех устройствах'))+
    (role?panel('Модерация',`<form id="moderate" class="tools"><label>Игрок<input name="id" placeholder="UUID игрока" required></label><label>Причина<input name="reason" maxlength="1000"></label>
    ${admin()||rules.moderatorCanBan?'<button value="ban">Блокировать</button>':''}${admin()||rules.moderatorCanUnban?'<button value="unban">Разблокировать</button>':''}</form>`):'')+
    `<details><summary>Удаление аккаунта</summary><form id="remove" class="tools"><input type="password" name="password" required placeholder="Подтвердите пароль" autocomplete="current-password"><button class="danger">Удалить аккаунт</button></form></details>`
}
async function click(a,id,value){
    switch(a){
        case 'auth': mode=id;auth();break
        case 'go': selected=null;await go(id);break
        case 'closeLobby':
            await api('/lobbies/close',{code:id})
            change++;await refresh();break
        case 'copyCode':
            if(navigator.clipboard)await navigator.clipboard.writeText(id)
            else {
                const range=document.createRange()
                range.selectNodeContents($('#invite'))
                const selection=window.getSelection()
                selection.removeAllRanges();selection.addRange(range)
                if(!document.execCommand('copy'))return toast('Код выделен. Нажмите Ctrl+C.')
            }
            toast('Код скопирован');break
        case 'logout': await api('/account/logout',{});out();break
        case 'all': if(confirm('Завершить все сеансы?')){await api('/account/sessions/revoke-all',{});out()}break
        case 'revoke': await api('/account/sessions/revoke',{id});if(id===login.session.id)out();else await go(page);break
        case 'join': {
            const ticket=await api('/matchmaking',{playerId:me(),rating:rules.initialRating,kind:+id})
            data.search.status={state:1,searchId:ticket.searchId}
            selected=null;change++;livePage()
            api(`/matchmaking/${me()}/${ticket.searchId}/wait`).then(found=>{
                if(found&&data.search.status.searchId===ticket.searchId){
                    data.search.status={state:2,match:found}
                    lastMatch=found.match.id
                    toast('Матч найден · '+short(lastMatch))
                    if(page==='queue'){selected=lastMatch;return go('arena')}
                }
            }).catch(e=>{if(e.status!==404&&e.name!=='TimeoutError')error(e)})
            break
        }
        case 'cancel': await api(`/matchmaking/${me()}/${id}`,undefined,'DELETE');change++;data.search.status={state:0};livePage();toast('Поиск отменён');break
        case 'access':{
            const check=await api('/console/games/'+selected+'/access/'+id)
            if($('#decision'))$('#decision').textContent=short(id)+' · Shoot · '+(check.allowed?'Разрешено':'Доступ запрещён')
            break
        }
        case 'watch': selected=id;await go('arena');break
        case 'move': await api(`/console/games/${id}/worker/${value}`,{});toast('Игра перенесена на Worker '+value);break
        case 'cmd': await send(id);break
        case 'leave': if(confirm('Покинуть матч?'))await send('Finish',{reason:5,playerId:me()});break
        case 'offset':offset=+id;await go('ratings');break
        case 'profile':modal(await matches(id));break
        case 'result':await result(id);break
        case 'commands':{
            const records=await api(`/matches/${id}/commands`)
            const start=+(value||0)
            modal(panel('История команд',commandsTable(records.slice(start,start+100))+`<div class="tools">${btn('commands:'+id+':'+(start-100),'Назад','',!start)}${btn('commands:'+id+':'+(start+100),'Далее','',start+100>=records.length)}</div>`))
            break
        }
        case 'play':await play(id);break
        case 'step':await seek(playback.index+Number(id));break
        case 'toggle':await seek(playback.index===playback.replay.commands.length?0:playback.index,!playback.running);break
        case 'verify':await api(`/replays/${id}/verify`,{});toast('Запись проверена. Итог совпадает.');break
        case 'delete':if(confirm('Удалить запись? Результат матча сохранится.')){await api('/replays/'+id,undefined,'DELETE');await go('replay')}break
        case 'close':$('#modal').close();break
    }
}
document.addEventListener('click',async e=>{
    const b=e.target.closest('button[data-a]')
    if(!b)return
    e.preventDefault()
    b.disabled=true
    try{await click(...b.dataset.a.split(':'))}catch(ex){error(ex)}finally{b.disabled=false}
})
document.addEventListener('submit',async e=>{
    e.preventDefault()
    const form=e.target,fields=Object.fromEntries(new FormData(form)),b=e.submitter
    if(b)b.disabled=true
    try{
        if(form.id==='auth'){
            const reply=await api('/account/'+mode,fields)
            if(!reply){toast(mode==='password/request'?'Если почта подключена, проверьте письмо':'Пароль обновлён');mode='login';auth();return}
            login=reply;sessionStorage.setItem('pilot',JSON.stringify(reply));await init()
        }
        if(form.id==='createLobby'||form.id==='joinLobby'){
            const create=form.id==='createLobby'
            if(create)for(const key of Object.keys(fields))if(key!=='name')fields[key]=Number(fields[key])
            try{
                await api(create?'/lobbies':'/lobbies/join',fields)
                change++
                await refresh()
            }catch(e){
                if(e.status===404)return toast('Код неверный или лобби закрыто')
                throw e
            }
        }
        if(form.id==='spawn'){
            const item={kind:fields.kind,id:objectId(),x:+fields.x,y:+fields.y,owner:me(),engine:fields.kind==='Rocket',fuel:Math.min(100,rules.gameplay.maxFuel)}
            await send('Spawn',{object:item})
        }
        if(form.id==='moderate'&&confirm('Подтвердить изменение доступа?')){await api('/account/'+b.value,fields);toast('Права доступа изменены')}
        if(form.id==='remove'&&confirm('Удалить аккаунт без возможности восстановления?')){await api('/account/delete',fields);out()}
    }catch(ex){error(ex)}finally{if(b)b.disabled=false}
})
document.addEventListener('keydown',e=>{
    if(page!=='arena'||e.repeat||$('#modal').open||e.target.closest('input,select,textarea')||e.ctrlKey||e.altKey||e.metaKey)return
    const op={KeyA:'Counterclockwise',KeyD:'Clockwise',KeyS:'StopRotation',KeyW:'EngineOn',KeyX:'EngineOff',Space:'Shoot'}[e.code]
    if(op){e.preventDefault();send(op).catch(error)}
})
async function refresh(){
    const request=change
    const status=await api('/console/status')
    if(request!==change)return
    if(role!==undefined&&role!==status.role){location.reload();return}
    traffic=status.role===2&&status.data.workers.some(w=>w.processed>(data?.workers[w.id]?.processed??w.processed))
    data=status.data;role=status.role;up=status.uptime
    if(!$('#live'))return
    $('#live').textContent=admin()?'В сети · '+clock(up):'В сети'
    $('#live').classList.remove('red')
    $('#warning').hidden=!data.storage?.failed
    const q=data.search.status,m=q.match?.match
    if(m){
        if(!lastMatch&&['queue','lobby'].includes(page)){selected=m.id;await go('arena')}
        if(!lastMatch)toast('Матч найден · '+short(m.id))
        lastMatch=m.id
    }else if(lastMatch&&q.state===0){
        const id=lastMatch;lastMatch=null
        if(selected===id){selected=null;await go('history');await result(id)}
        else if(page==='history'||page==='ratings'||page==='replay'&&!playback)await go(page)
        else toast('Матч завершён · '+short(id))
    }
    livePage()
}
async function schedule(){
    try{await refresh()}catch(e){
        if($('#live')){$('#live').textContent='Нет связи';$('#live').classList.add('red')}
    }
    setTimeout(schedule,document.hidden?3000:['queue','arena','lobby'].includes(page)?350:1200)
}
async function pollWorld(){
    if(page==='arena'&&selected&&!document.hidden){
        const rev=epoch,id=selected
        try{
            const state=await api('/console/games/'+id)
            if(rev===epoch&&id===selected){
                world=state;paint()
                if(state.finished&&state.match&&id!==lastMatch){selected=null;await go('server');await result(id)}
            }
        }catch(e){
            if(rev===epoch&&[403,404].includes(e.status)&&id!==lastMatch){selected=null;await go('server')}
        }
    }
    setTimeout(pollWorld,page==='arena'?95:200)
}
async function init(){
    if(!login)return auth()

    await refresh()
    rules=await api(admin()?'/console/rules':'/console/gameplay')
    shell()
    await go(['home','queue','arena','lobby'][data.search.status.state])
    schedule();pollWorld()
}
init().catch(e=>{error(e);$('#root').innerHTML=empty('Сервер недоступен. Обновите страницу для повторного подключения.')})
function objectId(){
    if(crypto.randomUUID)return crypto.randomUUID()
    const bytes=crypto.getRandomValues(new Uint8Array(16))
    bytes[6]=(bytes[6]&15)|64
    bytes[8]=(bytes[8]&63)|128
    return Array.from(bytes,(v,i)=>([4,6,8,10].includes(i)?'-':'')+v.toString(16).padStart(2,'0')).join('')
}
function lobbyFields(){
    const m=rules.matchmaking,g=rules.gameplay
    return [
        ['fuel','Топливо',m.initialShipFuel,1,g.maxFuel],
        ['rockets','Ракеты',m.initialShipRockets,0,100],
        ['rocketSpeed','Скорость ракеты',g.rocketSpeed,1,1000],
        ['distance','Дистанция старта',m.spawnDistance,2,1000],
        ['durationTicks','Длительность в тактах',rules.matchDurationTicks||180,1,10000],
        ['rocketLifetime','Срок жизни ракеты в тактах',g.rocketLifetime,1,10000],
        ['meteors','Метеориты',0,0,20],
        ['bonuses','Бонусы',0,0,20],
        ['moveFuel','Расход на движение',g.moveFuel,1,1000],
        ['rotateFuel','Расход на поворот',g.rotateFuel,1,1000],
        ['shotFuel','Расход на выстрел',g.shotFuel,1,1000],
        ['bonusFuel','Топливо в бонусе',g.bonusFuel,1,1000]
    ]
}
function lobbySummary(settings){
    return `<details class="lobbySummary"><summary>${esc(settings.name)} · Правила дуэли</summary>
    <div class="grid">${lobbyFields().map(([key,title])=>`<div class="line">${title}<b>${settings[key]}</b></div>`).join('')}</div></details>`
}
function lobbyPage(search,action){
    const lobby=search.lobby
    const key=lobby?.code??String(search.status.state)
    if($('#lobby')?.dataset.key===key)return
    let content
    if(lobby){
        const local=['localhost','127.0.0.1','[::1]'].includes(location.hostname)
        content=`<section class="invite"><small>ОЖИДАНИЕ СОПЕРНИКА · 1 / 2</small>
        <h2>${esc(lobby.settings.name)}</h2><strong id="invite">${lobby.code}</strong>
        <p>Код действует до ${new Date(lobby.expiresAt).toLocaleTimeString('ru-RU')}. Матч начнётся при подключении второго игрока.</p>
        <div class="tools">${btn('copyCode:'+lobby.code,'Скопировать код','primary')}${btn('closeLobby:'+lobby.code,'Закрыть лобби','danger')}</div></section>`+
        panel('Подключение с другого ноутбука',local?'<p>Сейчас открыт локальный адрес. Для игры по сети запустите сервер с параметром --lan и вашим IPv4, затем создайте лобби заново.</p>':
        `<p>Напарнику нужно открыть <b>${esc(location.origin)}</b> в той же сети, войти под своим аккаунтом и ввести код в разделе «Лобби».</p>`)+lobbySummary(lobby.settings)
    }else if(search.status.state){
        content=panel(search.status.state===2?'Вы уже в матче':'Вы уже ищете соперника',action)
    }else if(!rules.matchmaking.duelEnabled){
        content=empty('Дуэли отключены на сервере')
    }else{
        const inputs=lobbyFields().map(([key,title,v,min,max])=>`<label>${title}<input type="number" name="${key}" min="${min}" max="${max}" value="${Math.min(max,v)}" required></label>`)
        content=`<div class="rooms"><section><small>ПРИВАТНАЯ ДУЭЛЬ &nbsp; / &nbsp; 1 × 1</small><h2>Создать игру</h2>
        <p>Одинаковые условия для обоих игроков. Рейтинг Elo не меняется.</p>
        <form id="createLobby"><label>Название матча<input name="name" maxlength="48" required value="Орбита 01"></label>
        <div class="grid">${inputs.slice(0,8).join('')}</div>
        <details><summary>Расход топлива и бонусы</summary><div class="grid">${inputs.slice(8).join('')}</div></details>
        <button class="primary">Создать лобби →</button></form></section>
        <div><section><small>ПРИГЛАШЕНИЕ</small><h2>Войти по коду</h2>
        <form id="joinLobby"><label>Код лобби<input name="code" maxlength="8" minlength="8" placeholder="XXXXXXXX" autocomplete="off" required></label>
        <button class="primary">Подключиться</button></form>
        <p>После входа бой начнётся сразу.</p></section>
        <section><h3>Как играть вдвоём</h3><p>Откройте один сервер с двух устройств. Используйте разные аккаунты. Один из вас создаёт игру и передаёт второму одноразовый код.</p>
        <code>1 такт ≈ ${rules.matchmaking.pollIntervalMilliseconds} мс</code></section></div></div>`
    }
    show(`<div id="lobby" data-key="${key}">${content}</div>`)
}
