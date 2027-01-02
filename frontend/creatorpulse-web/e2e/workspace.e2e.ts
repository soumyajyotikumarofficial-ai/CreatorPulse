import { test as base, expect, Page, BrowserContext, chromium, firefox, request as apiRequest } from '@playwright/test';

// A temporary profile per worker avoids the cost of a fresh browser process on small machines.
// Only local fixture traffic is allowed. No normal browser profile is opened.
const test = base.extend<{}, {studio:BrowserContext}>({
  studio: [async ({}, use) => {
    const engine = process.env['PLAYWRIGHT_CHANNEL'] ? chromium : firefox;
    const context = await engine.launchPersistentContext('', {
      baseURL:'http://localhost:14200', viewport:{width:1440,height:990}, deviceScaleFactor:1.25,
      channel:process.env['PLAYWRIGHT_CHANNEL'] || undefined,
      headless:!process.env['VISIBLE_TOUR'],slowMo:process.env['VISIBLE_TOUR'] ? 450 : 0,
      timeout:600_000,reducedMotion:'reduce',
      args:engine===chromium ? ['--disable-gpu','--disable-extensions','--disable-background-networking'] : []
    });
    console.log('Browser ready');
    context.setDefaultTimeout(120_000);
    try { await use(context); } finally { await context.close(); }
  }, {scope:'worker',timeout:720_000}],
  page: async ({studio},use)=>{
    await studio.clearCookies();
    const tab = studio.pages()[0] || await studio.newPage();
    await tab.setViewportSize({width:1440,height:990});
    try { await use(tab); }
    finally {
      await tab.unrouteAll({behavior:'wait'});
      if (tab.url().startsWith('http://localhost:14200')) {
        await tab.evaluate(()=>{localStorage.clear();sessionStorage.clear();});
      }
      await tab.goto('about:blank');
      await studio.clearCookies();
    }
  }
});
import { randomUUID } from 'node:crypto';
import {mkdirSync} from 'node:fs';

async function capture(page:Page, name:string) {
  if (!process.env['STUDIO_TOUR'] && !process.env['STUDIO_CAPTURE']) return;
  const folder = '../../artifacts/studio';
  mkdirSync(folder,{recursive:true});
  if (name!=='01-login') await expect(page.locator('.demo')).toContainText('DEMO DATA');
  await page.evaluate(async()=>{ await document.fonts.ready; window.scrollTo(0,0); });
  if (process.env['VISIBLE_TOUR']) await page.waitForTimeout(1900);
  await page.screenshot({path:folder+'/'+name+'.png',animations:'disabled',fullPage:name==='03-account',
    style:'.profile-copy span{visibility:hidden!important}.notice{display:none!important}'});
}

test.beforeEach(async ({page}) => {
  await page.route('**/*', route => {
    const url = new URL(route.request().url());
    return url.origin === 'http://localhost:14200' ? route.continue() : route.abort();
  });
  await page.goto('/', {waitUntil:'domcontentloaded'});
  await page.addStyleTag({content:'*{transition:none!important;animation:none!important;scroll-behavior:auto!important}'});
  await expect(page.locator('.auth-submit')).toBeVisible();
  await expect(page.getByText('Continue with Google',{exact:true})).toHaveCount(0);
});

async function demo(page:Page) {
  await page.locator('.demo-login').click();
  await expect(page.locator('.identity-card').first()).toBeVisible();
  await expect(page.locator('.demo')).toContainText('DEMO DATA');
}

test('native registration, empty workspace, logout and login', async ({page})=>{
  const email = randomUUID()+'@example.test';
  const password = 'Test!2'+randomUUID();
  await page.locator('.auth-switch button').click();
  await page.getByLabel('Your name').fill('Playwright Creator');
  await page.getByLabel('Email address').fill(email);
  await page.getByLabel('Password',{exact:true}).fill(password);
  await page.getByLabel('Confirm password').fill(password+'x');
  await page.locator('.auth-submit').click();
  await expect(page.locator('.auth-error')).toContainText('Passwords must match');
  await page.getByLabel('Confirm password').fill(password);
  await page.locator('.auth-submit').click();
  await expect(page.getByText('Connect your first account')).toBeVisible();
  const other = await apiRequest.newContext({baseURL:'http://localhost:14200'});
  const otherCsrf = await (await other.get('/api/auth/csrf')).json();
  const login = await other.post('/api/auth/demo',{headers:{'X-CSRF-TOKEN':otherCsrf.requestToken}});
  expect(login.ok()).toBeTruthy();
  const guessed = (await (await other.get('/api/accounts')).json())[0].id;
  expect((await other.get('/api/accounts/'+guessed+'/evidence')).status()).toBe(200);
  await other.dispose();
  expect((await page.request.get('/api/accounts/'+guessed+'/dashboard')).status()).toBe(404);
  expect((await page.request.get('/api/accounts/'+guessed+'/evidence')).status()).toBe(404);
  expect((await page.request.get('/api/accounts/'+guessed+'/competitors')).status()).toBe(404);
  await page.locator('.directory button').click();
  await expect(page.getByText('Connect YouTube with Google')).toBeDisabled();
  await page.getByLabel('Sign out').click();
  await expect(page.locator('.auth-submit')).toBeVisible();
  expect((await page.request.get('/api/accounts')).status()).toBe(401);
  await expect(page.getByRole('heading',{name:'Welcome back'})).toBeVisible();
  await expect(page.getByLabel('Email address')).toHaveValue('');
  await page.getByLabel('Email address').fill(email);
  await page.getByLabel('Password',{exact:true}).fill(password);
  await page.locator('.auth-submit').click();
  await expect(page.getByText('Connect your first account')).toBeVisible();
  await expect(page.locator('.identity-card')).toHaveCount(0);
});

test('demo selection, content details, switching, AI Studio and theme', async ({page})=>{
  await capture(page,'01-login');
  await demo(page);
  await capture(page,'02-home');
  const first = await page.locator('.identity-card strong').first().innerText();
  const second = await page.locator('.identity-card strong').nth(1).innerText();
  await page.locator('.identity-card').first().click();
  await expect(page.locator('.account-picker')).toContainText(first);
  await expect(page.locator('.library-group')).toHaveCount(0);
  await expect(page.locator('.spotlight')).toBeVisible();
  await expect(page.locator('.spotlight strong')).not.toBeEmpty();
  await capture(page,'03-account');
  await page.getByRole('button',{name:'Content Library',exact:true}).click();
  const rows = page.locator('.library-group').filter({hasText:first}).locator('.library-post');
  await expect(rows.first()).toBeVisible();
  expect(await rows.count()).toBeLessThanOrEqual(3);
  await rows.first().click();
  await expect(page.locator('.detail-card h2')).toBeVisible();
  await page.getByLabel('Close content details').click();
  await page.locator('nav button').filter({hasText:'AI Studio'}).click();
  await page.getByText('Run AI analysis').click();
  await expect(page.getByText('deterministic-langgraph',{exact:true})).toBeVisible();
  await expect(page.locator('.report-view .idea').first()).toContainText('Evidence');
  await capture(page,'04-studio');
  await page.locator('.account-avatars button').nth(1).click();
  await expect(page.locator('.account-picker')).toContainText(second);
  await expect(page.getByText('deterministic-langgraph',{exact:true})).toHaveCount(0);
  const original = await page.locator('.shell').getAttribute('class');
  await page.getByLabel('Toggle theme').click();
  await expect(page.locator('.shell')).not.toHaveAttribute('class',original!);
  await expect(page.locator('.shell')).not.toHaveClass(/light/);
  for (const view of ['Audience Intelligence','Reports']) {
    await page.locator('nav button').filter({hasText:view}).click();
    await expect(page.locator('header h1')).toContainText(view);
    await expect(page.locator(view==='Reports'?'.report-view':'.demand')).toBeVisible();
  }
});

test('mobile demo navigation and provider restrictions', async ({page})=>{
  await page.setViewportSize({width:390,height:844});
  await demo(page);
  await capture(page,'06-mobile');
  await page.getByLabel('Toggle navigation').click();
  await page.locator('nav button').filter({hasText:'Connect accounts'}).click();
  await expect(page.getByText('Connect YouTube with Google')).toBeDisabled();
  await expect(page.getByText('Connect Instagram',{exact:true})).toHaveCount(0);
  expect(await page.evaluate(()=>document.documentElement.scrollWidth)).toBeLessThanOrEqual(391);
});

test('account-scoped mocked watchlist, unavailable metrics and evidence',async({page})=>{
  await demo(page);
  const directory=await (await page.request.get('/api/accounts')).json();
  const channel=directory.find((entry:{platform:string})=>entry.platform.toLowerCase()==='youtube');
  const prefix='/api/accounts/'+channel.id;
  expect((await page.request.get('/api/providers/youtube/authorize',{maxRedirects:0})).status()).toBe(409);
  await page.route('**/api/accounts', route=>route.fulfill({json:directory.map((entry:{id:string})=>
      entry.id===channel.id?{...entry,mode:'Live',profileImage:'/assets/yt-tech.svg',name:'Studio channel / demo data'}:entry)}));
  await page.route('**'+prefix+'/evidence',route=>route.fulfill({json:{history:[],runs:[],notes:[{id:'1',text:'Fixture note'}]}}));
  await page.route('**'+prefix+'/briefing',route=>route.fulfill({json:{
    provider:'Demo analysis',summary:'Demo evidence only',recommendations:[
      {title:'Try a desk tour',action:'Show the setup first.',evidence:'Synthetic sample',priority:'Exploratory'}],limitations:[]
  }}));
  await page.route('**'+prefix+'/competitors',route=>route.fulfill({json:[
    {channelId:'1',name:'The Frame Lab',image:'/assets/ig-arjun.svg',subscribers:62000,title:'One lens, three portraits',views:21600,likes:1700,comments:141,published:'2026-12-24',updated:'2026-12-27'},
    {channelId:'2',name:'Pixel Field',image:'/assets/yt-travel.svg',subscribers:null,title:'A monsoon in motion',views:9300,likes:401,comments:18,published:'2026-12-23',updated:'2026-12-27'},
    {channelId:'3',name:'Everyday Objects',image:'/assets/yt-tech.svg',subscribers:183000,title:'A tiny studio for two',views:53700,likes:3400,comments:273,published:'2026-12-26',updated:'2026-12-27'},
    {channelId:'4',name:'Studio Saffron',image:'/assets/ig-food.svg',subscribers:43200,title:'Colour stories at home',views:13800,likes:1100,comments:37,published:'2026-12-25',updated:'2026-12-27'}]}));
  await page.locator('nav button').filter({hasText:'Competitors'}).click();
  await page.locator('.identity-card').filter({hasText:'Studio channel / demo data'}).click();
  await expect(page.locator('.watch tbody tr')).toHaveCount(4);
  await expect(page.locator('.watch tbody tr').last()).toContainText('Unavailable');
  await expect(page.locator('.watch tbody tr').first()).toContainText('Everyday Objects');
  await capture(page,'05-competitors');
  await page.locator('nav button').filter({hasText:'AI Studio'}).click();
  await expect(page.getByText('Fixture note')).toBeVisible();
  await expect(page.locator('.report-view')).toContainText('Try a desk tour');
  await page.locator('.account-avatars button').first().click();
  await expect(page.getByText('Latest Five',{exact:true})).toBeVisible();
  await expect(page.getByText('Fixture note')).toHaveCount(0);
  await expect(page.getByText('Try a desk tour')).toHaveCount(0);
});
