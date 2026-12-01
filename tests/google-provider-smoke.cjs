const assert=require('node:assert/strict');
const {chromium}=require('playwright');
(async()=>{
  const url=process.env.PUPPY_TEST_URL;
  if(!url?.startsWith('https://puppy-record-book-hjpy'))throw Error('Explicit Firebase Hosting test URL required');
  const browser=await chromium.launch({headless:true,channel:'msedge'});
  try{
    const context=await browser.newContext({viewport:{width:390,height:844}});
    const page=await context.newPage();
    await page.goto(url,{waitUntil:'domcontentloaded'});
    await page.evaluate(()=>navigateToView('profile'));
    await page.waitForFunction(()=>!document.querySelector('#googleSignIn').disabled);
    const before=await page.evaluate(()=>JSON.stringify(state.records));
    const popupPromise=page.waitForEvent('popup',{timeout:10000}).catch(()=>null);
    await page.locator('#googleSignIn').click();
    const popup=await popupPromise;
    if(!popup){console.error(JSON.stringify(await page.evaluate(()=>({host:location.hostname,status:document.querySelector('#syncStatus').textContent,homeStatus:document.querySelector('#homeSyncStatus').textContent,busy:googleAccountUI.busy,codeLength:state.sync.code.length}))));throw Error('The Google sign-in popup was not opened');}
    await popup.waitForURL(u=>u.hostname==='accounts.google.com',{timeout:30000});
    const text=await popup.locator('body').innerText();
    assert.doesNotMatch(text,/redirect_uri_mismatch|invalid_client|Error 400|Access blocked:/i);
    const redirect=new URL(popup.url()).searchParams.get('redirect_uri');
    if(redirect)assert.match(redirect,/^https:\/\/puppy-record-book-hjpy\.(web\.app|firebaseapp\.com)\/__\/auth\/handler$/);
    await popup.close();
    await page.waitForFunction(()=>!googleAccountUI.busy);
    assert.equal(await page.evaluate(()=>JSON.stringify(state.records)),before);
    console.log(JSON.stringify({googleProviderOpened:true,configurationErrors:false,cancelPreservedLocalRecords:true,noCredentialsEntered:true}));
  }finally{await browser.close();}
})().catch(error=>{console.error(error.message);process.exitCode=1;});
