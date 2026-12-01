const fs=require('node:fs'),path=require('node:path'),os=require('node:os'),assert=require('node:assert/strict');
const {spawn}=require('node:child_process');
const {chromium}=require('playwright');
const config={apiKey:'fixture-key',projectId:'demo-puppy-auth',authDomain:'127.0.0.1',appId:'fixture-app',bookAccess:'invitation-v1'};
const code='a'.repeat(32),site='http://127.0.0.1:5009';
const jwt=[Buffer.from('{"alg":"none"}').toString('base64url'),Buffer.from(JSON.stringify({iss:'https://accounts.google.com',aud:'fixture.apps.googleusercontent.com',sub:'family@example.test',email:'family@example.test',email_verified:true})).toString('base64url'),''].join('.');
async function run(){
  const directory=fs.mkdtempSync(path.join(os.tmpdir(),'puppy-google-browser-'));
  let browser,child;
  const observed=[];
  const errors=[];
  try{
    browser=await chromium.launch({headless:true,channel:'msedge'});
    async function context(stored){
      const context=await browser.newContext({viewport:{width:390,height:844},isMobile:true,hasTouch:true,serviceWorkers:'block'});
      if(stored)await context.addInitScript(data=>{if(!localStorage.getItem('puppy-record-book-state'))localStorage.setItem('puppy-record-book-state',JSON.stringify(data));},stored);
      await context.route('**/__/firebase/init.json',r=>r.fulfill({contentType:'application/json',body:JSON.stringify(config)}));
      await context.route('**/firebase-client.js',r=>r.fulfill({contentType:'application/javascript',body:fs.readFileSync(path.join(__dirname,'../firebase-client.js'),'utf8')+`
        const originalCreate=PuppyFirebase.create;
        PuppyFirebase.create=async (config,prefix,options)=>{
          const services=await originalCreate(config,prefix,{...options,emulators:{auth:'http://127.0.0.1:9099',firestore:8089}});
          services.signInGoogle=async()=>{const a=await import('https://www.gstatic.com/firebasejs/10.12.5/firebase-auth.js'); return a.signInWithCredential(services.auth,a.GoogleAuthProvider.credential(${JSON.stringify(jwt)}));};
          return services;
        };` }));
      const page=await context.newPage();page.on('pageerror',error=>errors.push(error.message));observed.push(page);return {context,page};
    }
    const base={profile:{name:'Existing puppy',birthday:'2026-03-14',weightKg:6,updatedAt:'2026-11-10T11:00:00Z'},records:{'2026-11-10':[{id:'phone-before-google',type:'pee',time:'10:00',updatedAt:'2026-11-10T11:00:00Z'}]},bookmarks:{'2026-11-10':{bookmarked:true,note:'Keep this bookmark',updatedAt:'2026-11-10T11:00:00Z'}},sync:{code,firebaseConfig:JSON.stringify(config),lastSync:'2026-11-10T11:00:00Z'},_pendingSync:'fixture-pending'};
    const first=await context(base);
    await first.page.goto(site,{waitUntil:'domcontentloaded'});
    await first.page.waitForFunction(()=>firebaseLiveReader?.healthy()&&!state._pendingSync);
    console.log('Existing fixture connected');
    await first.page.evaluate(()=>navigateToView('profile'));
    assert.equal(await first.page.locator('#syncCode, #firebaseConfig').count(),0);
    await first.page.locator('#googleSignIn').click();
    await first.page.waitForFunction(()=>document.querySelector('#googleAccountLabel').textContent==='family@example.test'&&!googleAccountUI.busy);
    console.log('Existing fixture Google sign-in complete');
    assert.ok(await first.page.evaluate(()=>Object.values(state.records).flat().some(r=>r.id==='phone-before-google')));
    assert.equal(await first.page.evaluate(()=>state.bookmarks['2026-11-10'].note),'Keep this bookmark');
    assert.equal(await first.page.evaluate(()=>state.profile.name),'Existing puppy');
    const fresh=await context({sync:{code:'',firebaseConfig:JSON.stringify(config),lastSync:''},records:{}});
    await fresh.page.goto(site,{waitUntil:'domcontentloaded'});
    await fresh.page.evaluate(()=>navigateToView('profile'));
    await fresh.page.locator('[aria-label="App install and puppy book sync"]').screenshot({path:path.join(directory,'phone-google-account.png')});
    await fresh.page.locator('#googleSignIn').click();
    console.log('Fresh fixture Google sign-in clicked');
    await fresh.page.waitForFunction(()=>state.sync.code && Object.values(state.records).flat().some(r=>r.id==='phone-before-google'));
    assert.equal(await fresh.page.evaluate(()=>state.sync.code),code);
    assert.equal(await fresh.page.evaluate(()=>state.bookmarks['2026-11-10'].note),'Keep this bookmark');
    assert.equal(await fresh.page.locator('#profilePuppyName').inputValue(),'Existing puppy');
    await fresh.page.evaluate(()=>navigateToView('main'));
    assert.equal(await fresh.page.evaluate(()=>state.profile.name),'Existing puppy');
    await require('./photo-layout-browser.cjs').checkPhotoAndLayout(first.page,fresh.page);
    await first.page.evaluate(()=>navigateToView('profile'));
    await fresh.page.evaluate(()=>navigateToView('profile'));
    const before=await first.page.evaluate(()=>PuppySync.fingerprint(state));
    await first.page.locator('#googleSignOut').click();
    await first.page.waitForFunction(()=>googleAccountUI.paused);
    assert.equal(await first.page.evaluate(()=>PuppySync.fingerprint(state)),before);
    assert.equal(await first.page.evaluate(()=>hasFirebaseSettings()),false);
    for(const knownBook of [code,'']){
    const nativeDirectory=path.join(directory,knownBook?'existing-windows':'fresh-windows');fs.mkdirSync(nativeDirectory);
    fs.writeFileSync(path.join(nativeDirectory,'test-config.json'),JSON.stringify({firebaseConfig:config,code:knownBook,expectedBookCode:code}));
    const dll=path.join(__dirname,'../NativeWidget/bin/Release/native-widget-v35/PuppyQuickLog.dll');
    child=spawn('dotnet',[dll,'--google-emulator-test',nativeDirectory],{windowsHide:true,stdio:['ignore','pipe','pipe']});
    let output='';child.stdout.on('data',data=>output+=data);child.stderr.on('data',data=>output+=data);
    const finished=new Promise(resolve=>child.once('exit',status=>resolve(status)));
    const requestFile=path.join(nativeDirectory,'request-url.txt');
    for(let attempt=0;attempt<200&&!fs.existsSync(requestFile);attempt++){if(child.exitCode!==null)throw Error(output);await new Promise(resolve=>setTimeout(resolve,100));}
    assert.ok(fs.existsSync(requestFile),'Windows did not create a browser sign-in request');
    const target=new URL(fs.readFileSync(requestFile,'utf8'));
    const desktop=await fresh.context.newPage();desktop.on('pageerror',error=>errors.push(error.message));
    await desktop.goto(site+'/desktop-signin.html'+target.hash,{waitUntil:'domcontentloaded'});
    await desktop.locator('#approveDesktop').waitFor({state:'visible',timeout:30000});
    const id=new URLSearchParams(target.hash.slice(1)).get('session');
    assert.equal(await desktop.locator('#verificationCode').textContent(),(parseInt(id.slice(0,8),16)%1000000).toString().padStart(6,'0'));
    await desktop.locator('#approveDesktop').click();
    await desktop.waitForFunction(()=>document.querySelector('#authMessage').textContent.includes('sent securely'));
    assert.equal(await desktop.locator('#googleContinue').isVisible(),false);
    assert.equal(await desktop.locator('#verificationCode').isVisible(),false);
    assert.equal(await desktop.locator('#approveDesktop').isVisible(),false);
    assert.equal(await desktop.locator('#cancelDesktop').isVisible(),false);
    assert.equal(await finished,0,output);
    assert.match(output,/protected session restart passed/);
    await desktop.screenshot({path:path.join(directory,knownBook?'desktop-approved.png':'fresh-desktop-approved.png'),fullPage:true});
    }
    assert.deepEqual(errors,[]);
    console.log(JSON.stringify({googlePhoneSignInPreservedRecords:true,freshGoogleDeviceDiscoveredExistingBook:true,manualConnectionFieldsRemoved:true,signOutKeptLocalData:true,windowsEncryptedSignInVerified:true,freshWindowsDiscoveredExistingBook:true,protectedWindowsSessionRestart:true,syntheticScreenshots:directory}));
  }catch(error){for(const page of observed){try{console.error(JSON.stringify(await page.evaluate(()=>({code:state.sync.code,account:document.querySelector('#googleAccountLabel')?.textContent,busy:googleAccountUI?.busy,paused:googleAccountUI?.paused,pending:state._pendingSync,status:document.querySelector('#homeSyncStatus')?.textContent,recordIds:Object.values(state.records).flat().map(r=>r.id)}))));}catch{}}throw error;
  }finally{if(child&&child.exitCode===null){child.kill();await new Promise(resolve=>child.once('exit',resolve));}if(browser)await browser.close();}
}
module.exports={run};
if(require.main===module)run().catch(error=>{console.error(error.message);process.exitCode=1;});
