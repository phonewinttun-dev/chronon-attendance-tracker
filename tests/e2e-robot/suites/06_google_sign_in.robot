*** Settings ***
Documentation     Google is never contacted: Chrome DevTools supplies a client ID and a stand-in for google.accounts.id.
Library           SeleniumLibrary
Library           RequestsLibrary
Resource          ../resources/common.resource
Suite Setup       Open Google Sign In Suite
Suite Teardown    Close All Browsers
Test Teardown     Remove Page Scripts

*** Variables ***
@{PAGE_SCRIPTS}      @{EMPTY}
${GENERIC_ERROR}     Google sign-in could not be completed. Please try again or use your email and password.
${GOOGLE_BLOCK}      id:google-sign-in
${GOOGLE_BUTTON}     css:#google-sign-in button.fake-google
${GOOGLE_ERROR}      css:#google-sign-in [role='alert']
# Header and payload with a far future expiry, so the web app accepts the session. It is unsigned and the API refuses it.
${FAKE_JWT}          eyJhbGciOiJub25lIn0.eyJleHAiOjQxMDI0NDQ4MDB9.x
${CLIENT_ID_JS}      SEPARATOR=\n
...                  const realFetch = window.fetch.bind(window);
...                  window.googleRequests = 0;
...                  window.fetch = async (input, init) => {
...                  const url = typeof input === 'string' ? input : (input.url || String(input));
...                  if (url.includes('appsettings.json')) {
...                  const settings = await (await realFetch(url)).json();
...                  settings.GoogleAuth = { ClientId: 'stand-in.apps.googleusercontent.com' };
...                  return new Response(JSON.stringify(settings), { headers: { 'Content-Type': 'application/json' } });
...                  }
...                  if (url.includes('api/Auth/google')) {
...                  window.googleRequests++;
...                  const reply = window.googleReply;
...                  if (reply) {
...                  await new Promise((resolve) => setTimeout(resolve, reply.delay || 0));
...                  if (!reply.status) throw new TypeError('Failed to fetch');
...                  return new Response(JSON.stringify(reply.body), { status: reply.status, headers: { 'Content-Type': 'application/json' } });
...                  }
...                  }
...                  return realFetch(input, init);
...                  };
${GOOGLE_JS}         SEPARATOR=\n
...                  window.googleInitializeCalls = 0;
...                  let callback;
...                  window.google = { accounts: { id: {
...                  initialize: (options) => { window.googleInitializeCalls++; callback = options.callback; },
...                  renderButton: (container, options) => {
...                  const button = document.createElement('button');
...                  button.type = 'button'; button.className = 'fake-google'; button.textContent = 'Continue with Google';
...                  button.style.width = options.width + 'px'; button.style.height = '40px';
...                  button.onclick = () => callback({ credential: 'a.b.c' });
...                  container.replaceChildren(button);
...                  } } } };

*** Test Cases ***
01 Api Refuses Missing And Malformed Tokens With One Message
    [Tags]    security    api
    Create Session    google_api    ${API_URL}    verify=${False}
    FOR    ${body}    IN    {}    {"idToken": null}    {"idToken": ""}    {"idToken": "a.b.c"}
        ${headers}=    Create Dictionary    Content-Type=application/json
        ${resp}=    POST On Session    google_api    /api/Auth/google    data=${body}    headers=${headers}    expected_status=400
        Should Be Equal    ${resp.json()['message']}    ${GENERIC_ERROR}
    END

02 Option Is Absent When The Client Id Is Blank And The Email Form Works
    [Tags]    ux    browser
    FOR    ${page}    ${field}    IN    login    login-email    register    register-email
        Go To    ${WEB_URL}/${page}
        Wait For Blazor Ready
        Wait Until Element Is Visible    id:${field}    10s
        Page Should Not Contain Element    ${GOOGLE_BLOCK}
        ${scripts}=    Execute Javascript    return document.querySelectorAll('script[src*="accounts.google.com"]').length;
        Should Be Equal As Integers    ${scripts}    0
    END
    Go To    ${WEB_URL}/login
    Wait For Blazor Ready
    Input Text    id:login-email    nobody.google.suite@example.com
    Input Text    id:login-password    WrongPassword!1
    Click Button    css:button[type='submit']
    Wait Until Page Contains    Invalid email or password.    15s

03 Option Appears On Both Pages And Survives Moving Between Them
    [Tags]    ux    browser
    Use Google Stand In
    Open Page With Google    login
    Click Element    xpath://a[@href='register']
    Wait Until Location Contains    /register    10s
    Wait Until Element Is Visible    ${GOOGLE_BUTTON}    10s
    ${calls}=    Execute Javascript    return window.googleInitializeCalls;
    Should Be Equal As Integers    ${calls}    1
    # The answer must reach the page that is open now.
    Click Element    ${GOOGLE_BUTTON}
    Wait Until Element Contains    ${GOOGLE_ERROR}    ${GENERIC_ERROR}    15s
    Assert No Blazor Error Banner

04 Refused Token Shows An Announced Error And Allows Retry
    [Tags]    security    ux    browser
    Use Google Stand In
    Open Page With Google    login
    Click Element    ${GOOGLE_BUTTON}
    Wait Until Element Contains    ${GOOGLE_ERROR}    ${GENERIC_ERROR}    15s
    Click Element    ${GOOGLE_BUTTON}
    Wait Until Keyword Succeeds    10s    0.2s    Google Request Count Should Be    2
    Wait Until Element Contains    ${GOOGLE_ERROR}    ${GENERIC_ERROR}    15s

05 Server Answers Map To Safe Messages
    [Tags]    security    ux    browser
    Use Google Stand In
    Open Page With Google    login
    Google Reply Should Show    {status: 423, body: {isSuccess: false, message: 'Locked for now.'}}    Locked for now.
    Google Reply Should Show    {status: 429, body: {isSuccess: false, message: 'Slow down.'}}    Slow down.
    Google Reply Should Show    {status: 500, body: {isSuccess: false, message: 'Internal Server Error.'}}    ${GENERIC_ERROR}
    Google Reply Should Show    {status: 0}    Unable to connect to the server

06 Busy State Blocks A Repeat Submission
    [Tags]    ux    browser
    Use Google Stand In
    Open Page With Google    login
    Execute Javascript    window.googleReply = {status: 400, delay: 1500, body: {isSuccess: false, message: 'Refused.'}}; const b = document.querySelector('button.fake-google'); b.click(); setTimeout(() => b.click(), 300);
    Wait Until Element Contains    css:#google-sign-in [role='status']    Signing in with Google    5s
    ${busy}=    Get Element Attribute    ${GOOGLE_BLOCK}    aria-busy
    Should Be Equal    ${busy}    true
    Wait Until Element Contains    ${GOOGLE_ERROR}    Refused.    10s
    Google Request Count Should Be    1

07 Accepted Token Saves The Session And Opens The Dashboard
    [Tags]    e2e    browser
    Use Google Stand In
    Open Page With Google    login
    Execute Javascript    window.googleReply = {status: 200, body: {isSuccess: true, message: 'Login successful.', data: {accessToken: '${FAKE_JWT}', refreshToken: 'x', fullName: 'Stand In', email: 'stand.in@example.com', roleName: 'User', permissions: []}}};
    Click Element    ${GOOGLE_BUTTON}
    Wait Until Location Contains    /dashboard    10s
    ${name}=    Execute Javascript    return JSON.parse(localStorage.getItem('chronon_auth_session')).FullName;
    Should Be Equal    ${name}    Stand In
    Execute Javascript    localStorage.clear();

08 Google Script Failure Hides The Whole Option
    [Tags]    ux    browser
    Use Client Id Only
    Block Google Script
    Go To    ${WEB_URL}/login
    Wait For Blazor Ready
    Wait Until Page Does Not Contain Element    ${GOOGLE_BLOCK}    15s
    Element Should Be Visible    id:login-email
    Assert No Blazor Error Banner

*** Keywords ***
Open Google Sign In Suite
    Verify Local Api Healthy
    Open Chronon Browser

Run Devtools Command
    [Arguments]    ${command}    ${parameters}
    ${selenium}=    Get Library Instance    SeleniumLibrary
    ${result}=    Call Method    ${selenium.driver}    execute_cdp_cmd    ${command}    ${parameters}
    RETURN    ${result}

Add Page Script
    [Arguments]    ${source}
    ${parameters}=    Create Dictionary    source=${source}
    ${result}=    Run Devtools Command    Page.addScriptToEvaluateOnNewDocument    ${parameters}
    Set Test Variable    @{PAGE_SCRIPTS}    @{PAGE_SCRIPTS}    ${result}[identifier]

Use Client Id Only
    Set Test Variable    @{PAGE_SCRIPTS}    @{EMPTY}
    Add Page Script    ${CLIENT_ID_JS}

Use Google Stand In
    Use Client Id Only
    Add Page Script    ${GOOGLE_JS}

Block Google Script
    ${enable}=    Create Dictionary
    Run Devtools Command    Network.enable    ${enable}
    ${urls}=    Create List    *accounts.google.com*
    ${parameters}=    Create Dictionary    urls=${urls}
    Run Devtools Command    Network.setBlockedURLs    ${parameters}

Open Page With Google
    [Arguments]    ${page}
    Go To    ${WEB_URL}/${page}
    Wait For Blazor Ready
    Wait Until Element Is Visible    ${GOOGLE_BUTTON}    10s

Google Reply Should Show
    [Arguments]    ${reply}    ${message}
    Execute Javascript    window.googleReply = ${reply};
    Click Element    ${GOOGLE_BUTTON}
    Wait Until Element Contains    ${GOOGLE_ERROR}    ${message}    10s

Google Request Count Should Be
    [Arguments]    ${expected}
    ${count}=    Execute Javascript    return window.googleRequests;
    Should Be Equal As Integers    ${count}    ${expected}

Remove Page Scripts
    FOR    ${identifier}    IN    @{PAGE_SCRIPTS}
        ${parameters}=    Create Dictionary    identifier=${identifier}
        Run Devtools Command    Page.removeScriptToEvaluateOnNewDocument    ${parameters}
    END
