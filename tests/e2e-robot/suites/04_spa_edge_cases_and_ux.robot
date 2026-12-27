*** Settings ***
Library           SeleniumLibrary
Library           ../libraries/ChrononTestHelpers.py
Resource          ../resources/common.resource
Suite Setup       Setup Edge Case Suite
Suite Teardown    Close Browser And Cleanup E2e Data

*** Variables ***
${EDGE_USER}      ${NONE}

*** Keywords ***
Setup Edge Case Suite
    Verify Local Api Healthy
    ${user}=    Register And Verify User Via Api    ui_edge    Edge Case Student
    Set Suite Variable    ${EDGE_USER}    ${user}
    Open Chronon Browser

*** Test Cases ***
01 Unauthenticated Guest Redirected From Protected Routes To Login
    [Tags]    security    routing    e2e    browser
    # Confirm /register does not make unused unauthenticated GET /api/RolePermission/roles calls
    Go To    ${WEB_URL}/register
    Wait For Blazor Ready
    Wait Until Element Is Visible    id:register-email    15s
    ${roles_hits}=    Execute Javascript    return performance.getEntriesByType('resource').map(function(e){ return e.name; }).filter(function(n){ return n.toLowerCase().indexOf('rolepermission/roles') !== -1; });
    Should Be Empty    ${roles_hits}    msg=Unexpected unauthenticated RolePermission/roles requests on /register: ${roles_hits}

    FOR    ${route}    IN    /dashboard    /semesters    /modules    /sessions    /attendance    /calendar
        Go To    ${WEB_URL}${route}
        Wait For Blazor Ready
        Wait Until Location Contains    /login    15s
    END
    Assert No Blazor Error Banner

02 Authenticated Non-Admin User Blocked From Admin Pages Users And Roles
    [Tags]    security    rbac    routing    e2e    browser
    Go To    ${WEB_URL}/login
    Wait For Blazor Ready
    Wait Until Element Is Visible    id:login-email    15s
    Input Text        id:login-email       ${EDGE_USER['email']}
    Input Password    id:login-password    ${EDGE_USER['password']}
    Click Button      css:button[type='submit']
    Wait Until Location Contains    /dashboard    20s

    Page Should Not Contain Element    xpath://a[@href='users']
    Page Should Not Contain Element    xpath://a[@href='roles']
    Page Should Not Contain Element    xpath://a[@href='holidays']

    Go To    ${WEB_URL}/users
    Wait For Blazor Ready
    Page Should Not Contain    User Accounts & Sessions
    Assert No Blazor Error Banner

    Go To    ${WEB_URL}/roles
    Wait For Blazor Ready
    Page Should Not Contain    Role & Permission Management
    Assert No Blazor Error Banner

03 Direct Reload On Protected Routes And Unknown Route Handling
    [Tags]    routing    ux    e2e    browser
    FOR    ${route}    IN    /dashboard    /semesters    /modules    /attendance    /calendar
        Go To    ${WEB_URL}${route}
        Wait For Blazor Ready
        Reload Page
        Wait For Blazor Ready
        Location Should Contain    ${route}
        Assert No Blazor Error Banner
    END

    Go To    ${WEB_URL}/holidays
    Wait For Blazor Ready
    Page Should Not Contain    Add Holiday
    Assert No Blazor Error Banner

    Go To    ${WEB_URL}/this-route-does-not-exist-xyz
    Wait For Blazor Ready
    Assert No Blazor Error Banner

04 Mobile Viewport Responsive Drawer Renders Without Errors
    [Tags]    ux    responsive    e2e    browser
    Set Window Size    390    844
    Go To    ${WEB_URL}/dashboard
    Wait For Blazor Ready
    Wait Until Element Is Visible    xpath://button[@aria-label='Toggle Menu']    10s
    Click Element    xpath://button[@aria-label='Toggle Menu']
    Sleep    0.4s
    Assert No Blazor Error Banner
    Set Window Size    1440    900

05 Automated Browser Security Verification Zero Unpkg Requests CSP And Single Storage
    [Tags]    security    csp    browser
    Go To    ${WEB_URL}/dashboard
    Wait For Blazor Ready

    # Verify CSP meta tag exists in document head and does not allow unpkg
    ${csp_content}=    Execute Javascript    var m = document.querySelector('meta[http-equiv="Content-Security-Policy"]'); return m ? m.getAttribute('content') : '';
    Should Not Be Empty    ${csp_content}
    Should Not Contain    ${csp_content}    unpkg.com

    # Verify zero network requests were ever made to unpkg.com
    ${unpkg_hits}=    Execute Javascript    return performance.getEntriesByType('resource').map(function(e){ return e.name; }).filter(function(n){ return n.indexOf('unpkg.com') !== -1; });
    Should Be Empty    ${unpkg_hits}    msg=Unexpected unpkg.com requests detected: ${unpkg_hits}

    # Verify session token is stored in localStorage only (not duplicated into sessionStorage)
    ${has_local}=    Execute Javascript    return window.localStorage.getItem('chronon_auth_session') !== null;
    ${has_session}=    Execute Javascript    return window.sessionStorage.getItem('chronon_auth_session') !== null;
    Should Be True    ${has_local}
    Should Not Be True    ${has_session}
    Assert No Blazor Error Banner

06 Automated Browser Lockout UI Verification Shows 15 Minute Lockout Banner
    [Tags]    security    lockout    browser
    # Sign out first
    Click Element    xpath://button[@title='Sign Out']
    Wait Until Page Contains    Are you sure you want to sign out    10s
    Click Element    xpath://div[contains(@class,'neo-scrim')]//button[normalize-space(.)='Sign Out']
    Wait Until Location Contains    /login    15s

    Wait Until Element Is Visible    id:login-email    10s
    Input Text    id:login-email    ${EDGE_USER['email']}
    FOR    ${attempt}    IN RANGE    1    6
        Clear And Input Text    id:login-password    WrongBrowserPass!${attempt}
        Click Button    css:button[type='submit']
        Sleep    0.8s
    END

    Wait Until Page Contains    Account Temporarily Locked    15s
    Wait Until Page Contains    15 minutes    15s
    Assert No Blazor Error Banner
