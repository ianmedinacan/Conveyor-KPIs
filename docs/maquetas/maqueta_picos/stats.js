// estadística compartida por las maquetas
function lgamma(x){const c=[76.18009172947146,-86.50532032941677,24.01409824083091,-1.231739572450155,0.1208650973866179e-2,-0.5395239384953e-5];let y=x,t=x+5.5;t-=(x+.5)*Math.log(t);let s=1.000000000190015;for(const ci of c)s+=ci/++y;return -t+Math.log(2.5066282746310005*s/x);}
function betacf(a,b,x){let qab=a+b,qap=a+1,qam=a-1,c=1,d=1-qab*x/qap;if(Math.abs(d)<1e-30)d=1e-30;d=1/d;let h=d;for(let m=1;m<=200;m++){let m2=2*m,aa=m*(b-m)*x/((qam+m2)*(a+m2));d=1+aa*d;if(Math.abs(d)<1e-30)d=1e-30;c=1+aa/c;if(Math.abs(c)<1e-30)c=1e-30;d=1/d;h*=d*c;aa=-(a+m)*(qab+m)*x/((a+m2)*(qap+m2));d=1+aa*d;if(Math.abs(d)<1e-30)d=1e-30;c=1+aa/c;if(Math.abs(c)<1e-30)c=1e-30;d=1/d;const del=d*c;h*=del;if(Math.abs(del-1)<3e-7)break;}return h;}
function ibeta(a,b,x){if(x<=0)return 0;if(x>=1)return 1;const bt=Math.exp(lgamma(a+b)-lgamma(a)-lgamma(b)+a*Math.log(x)+b*Math.log(1-x));return x<(a+1)/(a+b+2)?bt*betacf(a,b,x)/a:1-bt*betacf(b,a,1-x)/b;}
const pT=(t,df)=>ibeta(df/2,.5,df/(df+t*t));   // p de dos colas
function recta(x,y){const n=x.length,mx=x.reduce((a,b)=>a+b)/n,my=y.reduce((a,b)=>a+b)/n;let sxy=0,sxx=0;x.forEach((xi,i)=>{sxy+=(xi-mx)*(y[i]-my);sxx+=(xi-mx)**2;});
  const m=sxx?sxy/sxx:0,b=my-m*mx,e=y.map((yi,i)=>yi-(b+m*x[i])),s=n>2?Math.sqrt(e.reduce((a,v)=>a+v*v,0)/(n-2)):NaN,ee=s/Math.sqrt(sxx),t=m/ee;
  return {m,b,s,ee,t,p:n>2?pT(Math.abs(t),n-2):NaN,n,my};}
function welch(a,b){const m=(v)=>v.reduce((s,x)=>s+x,0)/v.length,vr=(v,mu)=>v.reduce((s,x)=>s+(x-mu)**2,0)/(v.length-1);
  const ma=m(a),mb=m(b),va=vr(a,ma)/a.length,vb=vr(b,mb)/b.length,t=(mb-ma)/Math.sqrt(va+vb),df=(va+vb)**2/(va*va/(a.length-1)+vb*vb/(b.length-1));return {ma,mb,d:mb-ma,t,p:pT(Math.abs(t),df)};}
const nf=(x,d=2)=>(x==null||isNaN(x))?"–":x.toLocaleString("es-MX",{minimumFractionDigits:d,maximumFractionDigits:d});
const dc=(s)=>s.slice(8,10)+"/"+s.slice(5,7);
const pf=(p)=>p<0.001?"< 0.001":nf(p,3);
// datos por motor: [dia, prom, desv, pico, pico_arranque, min_amarillo, arranques, horas]
const MOT=Object.fromEntries(Object.entries(DATOS).map(([k,v])=>[k,v.map(([dia,pr,de,pi,pa,am,ar,h])=>({dia,pr,de,pi,pa,am:am||0,ar,h,x:(new Date(dia)-new Date("2026-10-01"))/864e5}))]));
// eventos de EJEMPLO (no están en la bitácora real)
const EVENTOS=[{dia:"2026-10-13",tipo:"Lubricación de cadena",reinicia:false,motores:["*"]},{dia:"2026-10-24",tipo:"Cambio de baleros en curvas",reinicia:true,motores:["4"]}];
function tramos(d,ev){const cortes=ev.map(e=>e.dia);const t=[];let ini=0;const lims=[...cortes,"9999"];let k=0;
  for(const c of lims){const seg=d.filter(r=>r.dia>=(k?cortes[k-1]:"0000")&&r.dia<c);if(seg.length)t.push({desde:seg[0].dia,hasta:seg[seg.length-1].dia,dias:seg,evento:k?ev[k-1]:null});k++;}return t;}
// Serie de tiempo interrumpida: y = b0 + b1·(t−t0) + b2·D [+ b3·(t−t0)·D]; devuelve el salto b2 con su p
function inv(M){const k=M.length,A=M.map((r,i)=>[...r,...Array.from({length:k},(_,j)=>+(i===j))]);for(let i=0;i<k;i++){let p=i;for(let r=i+1;r<k;r++)if(Math.abs(A[r][i])>Math.abs(A[p][i]))p=r;[A[i],A[p]]=[A[p],A[i]];const d=A[i][i];for(let j=0;j<2*k;j++)A[i][j]/=d;for(let r=0;r<k;r++)if(r!==i){const f=A[r][i];for(let j=0;j<2*k;j++)A[r][j]-=f*A[i][j];}}return A.map(r=>r.slice(k));}
function its(xs,ys,t0){const nd=xs.filter(x=>x>=t0).length,pend=nd>=5;
  const X=xs.map(x=>{const D=x>=t0?1:0;return pend?[1,x-t0,D,(x-t0)*D]:[1,x-t0,D];}),k=X[0].length,n=ys.length;
  const XtX=Array.from({length:k},(_,a)=>Array.from({length:k},(_,c)=>X.reduce((s,r)=>s+r[a]*r[c],0))),Xty=Array.from({length:k},(_,a)=>X.reduce((s,r,i)=>s+r[a]*ys[i],0));
  const I=inv(XtX),b=I.map(r=>r.reduce((s,v,j)=>s+v*Xty[j],0)),e=ys.map((y,i)=>y-X[i].reduce((s,v,j)=>s+v*b[j],0)),df=n-k,s2=e.reduce((s,v)=>s+v*v,0)/df;
  const ee=Math.sqrt(I[2][2]*s2),t=b[2]/ee;return {salto:b[2],ee,p:pT(Math.abs(t),df),pend,df};}
// Regla del resultado (combinada)
function veredicto(w,s,nDesp){if(nDesp<7)return {c:"pre",t:(s.p<0.05||w.p<0.05)?"Preliminar · "+(w.d<0?"bajó":"subió"):"Preliminar"};
  if(s.p<0.05&&Math.sign(s.salto)===Math.sign(w.d))return {c:"sig",t:"Tuvo efecto · "+(w.d<0?"bajó":"subió")};
  if(w.p<0.05)return {c:"no",t:"Se debe a la tendencia, no al cambio"};return {c:"no",t:"Sin efecto claro"};}
