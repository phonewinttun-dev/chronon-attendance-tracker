*** Settings ***
Library    SeleniumLibrary
Library    RequestsLibrary
Library    Collections
Library    String
Library    ../libraries/ChrononTestHelpers.py

*** Variables ***
${API_URL}         https://localhost:7019
${WEB_URL}         https://localhost:7094
${HEADLESS}        True
${DEFAULT_PASS}    ChrononE2E!2026
${UPDATED_PASS}    ChrononReset!2026

*** Keywords ***
Verify Local Api Healthy
    Create Session    health    ${API_URL}    verify=${False}
    ${resp}=    GET On Session    health    /health    expected_status=200
    Should Contain    ${resp.text}    Healthy

Open Chronon Browser
    ${opts}=    Evaluate    sys.modules['selenium.webdriver'].ChromeOptions()    sys, selenium.webdriver
    Call Method    ${opts}    add_argument    --ignore-certificate-errors
    Call Method    ${opts}    add_argument    --allow-insecure-localhost
    Call Method    ${opts}    add_argument    --window-size\=1440,900
    Call Method    ${opts}    add_argument    --no-sandbox
    Call Method    ${opts}    add_argument    --disable-dev-shm-usage
    IF    '${HEADLESS}' == 'True'
        Call Method    ${opts}    add_argument    --headless\=new
    END
    Call Method    ${opts}    set_capability    goog:loggingPrefs    ${{{"browser": "SEVERE"}}}
    Open Browser    ${WEB_URL}    chrome    options=${opts}
    Set Selenium Timeout    20s
    Set Selenium Implicit Wait    0.5s
    Wait For Blazor Ready

Wait For Blazor Ready
    Wait Until Page Does Not Contain    Initializing Attendance System    30s
    Sleep    0.4s
    Assert No Blazor Error Banner

Assert No Blazor Error Banner
    ${visible}=    Run Keyword And Return Status    Element Should Be Visible    id:blazor-error-ui
    IF    ${visible}
        Capture Page Screenshot
        Fail    Blazor unhandled error banner (#blazor-error-ui) is visible!
    END

Collect Severe Browser Console Logs
    ${logs}=    Evaluate    selenium_lib.driver.get_log('browser')    namespace=${{'selenium_lib': $SELENIUM_LIB}}
    RETURN    ${logs}

Get Severe Browser Errors
    ${driver}=    Evaluate    $SELENIUM.driver    modules=SeleniumLibrary
    RETURN    ${driver}

Select Custom Dropdown Option By Button Id
    [Arguments]    ${button_id}    ${option_text}
    Wait Until Element Is Visible    id:${button_id}    10s
    Click Element    id:${button_id}
    ${opt_xpath}=    Set Variable    xpath://div[@role='listbox']//div[@role='option' and contains(normalize-space(.), "${option_text}")]
    Wait Until Element Is Visible    ${opt_xpath}    10s
    Click Element    ${opt_xpath}
    Sleep    0.2s

Clear And Input Text
    [Arguments]    ${locator}    ${text}
    Wait Until Element Is Visible    ${locator}    10s
    Click Element    ${locator}
    Press Keys    ${locator}    CTRL+a    BACKSPACE
    Input Text    ${locator}    ${text}

Register And Verify User Via Api
    [Arguments]    ${prefix}    ${full_name}    ${password}=${DEFAULT_PASS}
    ${email}=    Generate Unique Plus Email    ${prefix}
    ${ts}=    Current Epoch Seconds
    Create Session    auth_api    ${API_URL}    verify=${False}
    ${reg_body}=    Create Dictionary
    ...    fullName=${full_name}
    ...    email=${email}
    ...    mobileNum=+95912345678
    ...    password=${password}
    ...    confirmPassword=${password}
    ${reg_resp}=    POST On Session    auth_api    /api/Auth/register    json=${reg_body}    expected_status=200
    ${otp}=    Fetch Latest Otp From Gmail    ${email}    Verify your Chronon email    60    ${ts}
    ${ver_body}=    Create Dictionary
    ...    email=${email}
    ...    code=${otp}
    ...    password=${password}
    ${ver_resp}=    POST On Session    auth_api    /api/Auth/verify-email    json=${ver_body}    expected_status=200
    ${data}=    Set Variable    ${ver_resp.json()['data']}
    ${result}=    Create Dictionary
    ...    email=${email}
    ...    password=${password}
    ...    accessToken=${data['accessToken']}
    ...    refreshToken=${data['refreshToken']}
    RETURN    ${result}

Close Browser And Cleanup E2e Data
    Run Keyword And Ignore Error    Close All Browsers
    Cleanup E2e Users From Local Db    %+chronon.%
