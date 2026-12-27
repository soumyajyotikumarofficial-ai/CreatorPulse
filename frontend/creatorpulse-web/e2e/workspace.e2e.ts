import { test, expect, Page } from '@playwright/test';
import { randomUUID } from 'node:crypto';

test.beforeEach(async ({page}) => {
  await page.route('**/*', route => {
    const url = new URL(route.request().url());
    return url.hostname === 'localhost' ? route.continue() : route.abort();
  });
  await page.goto('/', {waitUntil:'domcontentloaded'});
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
  await page.locator('.directory button').click();
  await expect(page.getByText('Connect YouTube with Google')).toBeDisabled();
  await page.getByLabel('Sign out').click();
  await page.getByLabel('Email address').fill(email);
  await page.getByLabel('Password',{exact:true}).fill(password);
  await page.locator('.auth-submit').click();
  await expect(page.getByText('Connect your first account')).toBeVisible();
  await expect(page.locator('.identity-card')).toHaveCount(0);
});

test('demo selection, content details, switching, AI Studio and theme', async ({page})=>{
  await demo(page);
  const first = await page.locator('.identity-card strong').first().innerText();
  const second = await page.locator('.identity-card strong').nth(1).innerText();
  await page.locator('.identity-card').first().click();
  await expect(page.getByText('Latest Five',{exact:true})).toBeVisible();
  await expect(page.locator('.account-picker')).toContainText(first);
  const rows = page.locator('.content-panel').filter({hasText:'Latest Five'}).locator('.content-row');
  await expect(rows.first()).toBeVisible();
  expect(await rows.count()).toBeLessThanOrEqual(5);
  await rows.first().click();
  await expect(page.locator('.detail-card h2')).toBeVisible();
  await page.getByLabel('Close content details').click();
  await page.locator('nav button').filter({hasText:'AI Studio'}).click();
  await page.getByText('Run AI analysis').click();
  await expect(page.getByText('deterministic-langgraph',{exact:true})).toBeVisible();
  await page.locator('.account-avatars button').nth(1).click();
  await expect(page.locator('.account-picker')).toContainText(second);
  await expect(page.getByText('deterministic-langgraph',{exact:true})).toHaveCount(0);
  const original = await page.locator('.shell').getAttribute('class');
  await page.getByLabel('Toggle theme').click();
  await expect(page.locator('.shell')).not.toHaveAttribute('class',original!);
});

test('mobile demo navigation and provider restrictions', async ({page})=>{
  await page.setViewportSize({width:390,height:844});
  await demo(page);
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
  await page.route('**/api/accounts', route=>route.fulfill({json:directory.map((entry:{id:string})=>
      entry.id===channel.id?{...entry,mode:'Fixture',name:'Mock channel / test data'}:entry).map((entry:{id:string})=>
      entry.id===channel.id?{...entry,mode:'Live'}:entry)}));
  await page.route('**'+prefix+'/evidence',route=>route.fulfill({json:{history:[],runs:[],notes:[{id:'1',text:'Fixture note'}]}}));
  await page.route('**'+prefix+'/briefing',route=>route.fulfill({status:204}));
  await page.route('**'+prefix+'/competitors',route=>route.fulfill({json:[
    {channelId:'1',name:'Mock public channel',subscribers:10000,updated:'2026-12-01'},
    {channelId:'2',name:'Mock hidden channel',subscribers:null,updated:'2026-12-01'}]}));
  await page.locator('nav button').filter({hasText:'Competitors'}).click();
  await page.locator('.identity-card').filter({hasText:'Mock channel / test data'}).click();
  await expect(page.locator('.watch tbody tr')).toHaveCount(2);
  await expect(page.locator('.watch tbody tr').last()).toContainText('Unavailable');
  await expect(page.getByText('Fixture note')).toBeVisible();
  await page.locator('.account-picker').click();
  await expect(page.getByText('Fixture note')).toHaveCount(0);
});
