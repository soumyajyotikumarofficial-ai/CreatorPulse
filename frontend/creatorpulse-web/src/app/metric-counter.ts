import { Directive, ElementRef, Input, OnDestroy, inject } from '@angular/core';

@Directive({selector:'[metricCounter]', standalone:true})
export class MetricCounter implements OnDestroy {
  private el=inject(ElementRef<HTMLElement>).nativeElement;
  private frame?:number;

  @Input() set metricCounter(input:string|null) {
    const label=input??'Unavailable';
    this.ngOnDestroy();
    this.el.textContent=label;
    this.el.setAttribute('aria-label',label);
    const parts=/^(\d+)(?:\.(\d+))?([KM%]?)$/.exec(label.replaceAll(',',''));
    if(!parts || !globalThis.matchMedia?.('(prefers-reduced-motion: no-preference)').matches)return;
    const value=parseFloat(label.replaceAll(',',''));
    const start=performance.now();
    const tick=(time:number)=>{
      const t=Math.min(1,Math.max(0,(time-start)/520));
      this.el.textContent=t===1 ? label : (value*(1-(1-t)**3)).toFixed(parts[2]?.length??0)+parts[3];
      if(t<1)this.frame=requestAnimationFrame(tick);
    };
    this.frame=requestAnimationFrame(tick);
  }
  ngOnDestroy(){if(this.frame!==undefined)cancelAnimationFrame(this.frame);}
}
