export function drawWorld(canvas,world,me){
    if (!canvas || !world) return
    const w=canvas.clientWidth,h=canvas.clientHeight, d=window.devicePixelRatio || 1
    canvas.width=w*d; canvas.height=h*d
    const c=canvas.getContext('2d')
    c.scale(d,d)
    const bodies=world.objects
    const xs=bodies.map(o=>o.x),ys=bodies.map(o=>o.y)
    const left=Math.min(0,...xs),right=Math.max(30,...xs),top=Math.min(-6,...ys),bottom=Math.max(6,...ys)
    const zoom=Math.min((w-80)/(right-left),(h-80)/(bottom-top),24)
    const x0=w/2-(left+right)*zoom/2,y0=h/2-(top+bottom)*zoom/2
    const step=zoom*Math.max(1,Math.ceil(28/zoom))
    c.fillStyle='#849bd8'
    for(let i=1;i<138;i++)c.fillRect((i*i*127)%w,(i*151)%h,i%3===0?1.4:.7,1)
    c.strokeStyle='#91afff18';c.beginPath()
    for(let x=x0%step;x<w;x+=step){c.moveTo(x,0);c.lineTo(x,h)}
    for(let y=y0%step;y<h;y+=step){c.moveTo(0,y);c.lineTo(w,y)}
    c.stroke()
    for(const o of bodies){
        const mine=o.owner===me || bodies.some(b=>b.id===o.owner && b.owner===me)
        const color=o.kind==='Bonus'?'#ffcd76':mine?'#5eebd9':'#ff829f'
        c.save();c.translate(x0+o.x*zoom,y0+o.y*zoom)
        c.fillStyle=color;c.shadowColor=color;c.shadowBlur=14
        if(o.kind!=='Rocket'){
            c.textAlign="center";c.font="bold 11px monospace"
            c.fillText(o.kind==='Bonus'?'+':o.kind==='Tanker'?'T':mine?'ВЫ':o.id.slice(0,5),0,-24)
        }
        c.rotate(o.direction*Math.PI/4)
        if(o.kind==='Meteor'){
            c.fillStyle='#b9abc4'
            c.fill(new Path2D('M-8 -7L2 -11 10 -4 9 6 0 11 -10 4Z'))
        }
        else if(o.kind==='Rocket')c.fillRect(-6,-2,12,4)
        else if(o.kind==='Bonus')c.fillRect(-5,-5,10,10)
        else {
            if(o.engine){c.fillStyle='#fec577';c.fill(new Path2D('M-6 -4L-24 0 -6 4Z'))}
            c.fillStyle=color
            c.fill(new Path2D(o.kind==='Tanker'?'M15 0L6 10H-12V-10H6Z':'M17 0L-13 12 -7 0 -13 -12Z'))
            c.fillStyle='#182444';c.fill(new Path2D('M9 0L-4 4 -4 -4Z'))
        }
        c.restore()
    }
}
