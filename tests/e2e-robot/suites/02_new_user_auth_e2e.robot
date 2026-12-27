*** Settings ***
Library           SeleniumLibrary
Library           RequestsLibrary
Library           ../libraries/ChrononTestHelpers.py
Resource          ../resources/common.resource
Suite Setup       Setup Auth Browser Suite
Suite Teardown    Close Browser And Cleanup E2e Data

*** Variables ***
${E2E_EMAIL}      ${EMPTY}

*** Keywords ***
Setup Auth Browser Suite
    Verify Local Api Healthy
    Open Chronon Browser

*** Test Cases ***
01 New User Registers Via UI And Verifies With Real Gmail OTP
    [Tags]    smoke    auth    e2e    browser
    ${email}=    Generate Unique Plus Email    ui_auth
    Set Suite Variable    ${E2E_EMAIL}    ${email}
    ${ts}=    Current Epoch Seconds

    Go To    ${WEB_URL}/register
    Wait For Blazor Ready
    Wait Until Element Is Visible    id:register-fullname    15s
    Input Text        id:register-fullname            New E2E Student
    Input Text        id:register-email               ${email}
    Input Text        id:register-mobile              +95977788899
    Input Password    id:register-password            ${DEFAULT_PASS}
    Input Password    id:register-confirm-password    ${DEFAULT_PASS}
    Click Button      css:button[type='submit']

    Wait Until Location Contains    /verify-email    20s
    Assert No Blazor Error Banner

    ${otp}=    Fetch Latest Otp From Gmail    ${email}    Verify your Chronon email    60    ${ts}
    Wait Until Element Is Visible    id:verify-otp-code    10s
    Input Text        id:verify-otp-code    ${otp}
    Input Password    id:verify-password    ${DEFAULT_PASS}
    Click Button      css:button[type='submit']

    Wait Until Location Contains    /dashboard    20s
    Wait Until Page Contains        No Semesters Found    15s
    Assert No Blazor Error Banner

    # Confirm DB state in Local Supabase postgres
    ${db_user}=    Get User State From Local Db    ${email}
    Should Not Be Equal    ${db_user}    ${NONE}
    Should Be True    ${db_user['isEmailVerified']}

02 Session Persists On Reload And Clean Sign Out Works
    [Tags]    auth    e2e    browser
    Reload Page
    Wait For Blazor Ready
    Location Should Contain    /dashboard
    Wait Until Page Contains    No Semesters Found    15s

    # Click Sign Out button in sidebar & confirm dialog
    Click Element    xpath://button[@title='Sign Out']
    Wait Until Page Contains    Are you sure you want to sign out    10s
    Click Element    xpath://div[contains(@class,'neo-scrim')]//button[normalize-space(.)='Sign Out']
    Wait Until Location Contains    /login    15s
    Assert No Blazor Error Banner

03 Sign In With Verified Account Works
    [Tags]    auth    e2e    browser
    Wait Until Element Is Visible    id:login-email    15s
    Input Text        id:login-email       ${E2E_EMAIL}
    Input Password    id:login-password    ${DEFAULT_PASS}
    Click Button      css:button[type='submit']
    Wait Until Location Contains    /dashboard    20s
    Wait Until Page Contains        No Semesters Found    15s
    Assert No Blazor Error Banner

    # Sign out before Forgot Password flow
    Click Element    xpath://button[@title='Sign Out']
    Wait Until Page Contains    Are you sure you want to sign out    10s
    Click Element    xpath://div[contains(@class,'neo-scrim')]//button[normalize-space(.)='Sign Out']
    Wait Until Location Contains    /login    15s

04 Forgot Password And Reset Password With Real Gmail OTP
    [Tags]    auth    otp    e2e    browser
    ${ts}=    Current Epoch Seconds
    Click Element    xpath://a[@href='forgot-password']
    Wait Until Location Contains    /forgot-password    10s
    Wait Until Element Is Visible    id:forgot-email    10s
    Input Text    id:forgot-email    ${E2E_EMAIL}
    Click Button    css:button[type='submit']

    Wait Until Element Is Visible    xpath://a[contains(@href,'reset-password')]    20s
    Click Element    xpath://a[contains(@href,'reset-password')]
    Wait Until Location Contains    /reset-password    10s

    ${reset_otp}=    Fetch Latest Otp From Gmail    ${E2E_EMAIL}    Reset your Chronon password    60    ${ts}
    Wait Until Element Is Visible    id:reset-code    10s
    Input Text        id:reset-code                ${reset_otp}
    Input Password    id:reset-new-password        ${UPDATED_PASS}
    Input Password    id:reset-confirm-password    ${UPDATED_PASS}
    Click Button      css:button[type='submit']

    Wait Until Location Contains    /login    20s
    Assert No Blazor Error Banner

    # Old password must fail
    Wait Until Element Is Visible    id:login-email    10s
    Input Text        id:login-email       ${E2E_EMAIL}
    Input Password    id:login-password    ${DEFAULT_PASS}
    Click Button      css:button[type='submit']
    Wait Until Page Contains    Invalid email or password    15s

    # New password must succeed
    Clear And Input Text    id:login-password    ${UPDATED_PASS}
    Click Button      css:button[type='submit']
    Wait Until Location Contains    /dashboard    20s
    Assert No Blazor Error Banner
