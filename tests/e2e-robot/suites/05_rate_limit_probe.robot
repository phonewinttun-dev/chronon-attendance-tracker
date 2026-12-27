*** Settings ***
Library    RequestsLibrary
Resource   ../resources/common.resource

*** Test Cases ***
01 Auth Policy Enforces 429 Too Many Requests After 20 Requests Per Minute
    [Tags]    security    rate-limit
    Create Session    rl    ${API_URL}    verify=${False}
    ${body}=    Create Dictionary    email=ratelimit.probe@example.com    password=WrongPassword!1
    ${got_429}=    Set Variable    ${False}
    FOR    ${i}    IN RANGE    1    25
        ${resp}=    POST On Session    rl    /api/Auth/login    json=${body}    expected_status=any
        IF    ${resp.status_code} == 429
            ${got_429}=    Set Variable    ${True}
            Log    Rate limit triggered on attempt ${i}: ${resp.text}
            BREAK
        END
    END
    Should Be True    ${got_429}    msg=Expected HTTP 429 Too Many Requests within 24 auth requests on auth-policy (20/min)!
