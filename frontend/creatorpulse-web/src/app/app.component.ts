import { Component, computed, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { HttpClient } from '@angular/common/http';

interface SocialAccount { id:string; platform:string; name:string; handle:string; profileImage:string; followers:number; status:string; mode:string }
interface ContentItem { id:string; accountId:string; platform:string; title:string; format:string; thumbnail:string; publishedAt:string; views:number; likes:number; comments:number; engagementRate:number }

@Component({selector:'app-root',standalone:true,imports:[CommonModule],templateUrl:'./app.component.html',styleUrl:'../../styles.css'})
export class AppComponent {
  dateRange=signal('Last 30 days'); accounts=signal<SocialAccount[]>([]); content=signal<ContentItem[]>([]); selected=signal('all'); loading=signal(true); theme=signal('dark');
  report=signal<any>(null); overview=signal<any>(null); nav=signal('Overview');
  syncing=signal(false); notice=signal('');
  constructor(private http:HttpClient){
    this.http.get<any>('http://localhost:5078/api/dashboard').subscribe({next:d=>{this.overview.set(d);this.accounts.set(d.accounts||[]);this.content.set(d.topContent||[]);this.loading.set(false)},error:()=>this.loading.set(false)});
    this.http.get<any>('http://localhost:5078/api/reports/daily').subscribe(r=>this.report.set(r));
  }
  filteredContent=computed(()=>this.selected()==='all'?this.content():this.content().filter(c=>c.accountId===this.selected()));
  selectAccount(id:string){this.selected.set(id); if(id!=='all') this.http.get<ContentItem[]>(`http://localhost:5078/api/accounts/${id}/content`).subscribe(v=>this.content.set(v)); else this.http.get<any>('http://localhost:5078/api/dashboard').subscribe(d=>this.content.set(d.topContent||[]));}
  setNav(value:string){this.nav.set(value)}
  setDateRange(value:string){this.dateRange.set(value)}
  syncAll(){this.syncing.set(true); window.setTimeout(()=>{this.syncing.set(false);this.notice.set('Demo synchronization complete');window.setTimeout(()=>this.notice.set(''),2500)},700)}
  compact(v:number){return v>=1_000_000?(v/1_000_000).toFixed(1)+'M':v>=1000?(v/1000).toFixed(1)+'K':''+v}
  toggleTheme(){this.theme.set(this.theme()==='dark'?'light':'dark')}
}
