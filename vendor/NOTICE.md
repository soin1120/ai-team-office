# 가져온 오픈소스 (모두 MIT 라이선스)

## pixtuoid — https://github.com/pixtuoid/pixtuoid
- 가져온 것: crates/pixtuoid-scene/sprites/default 의 픽셀 그림(.sprite)과 팔레트(pack.toml)를 그대로 복사 → sprites/
- 쓰는 곳: 개발/tools/build-pixel-pack.js 가 src/pixelPack.json 으로 바꾸고, src/office.js(픽셀 사무실)가 그린다.
- 음영(ramp) 계산은 pixtuoid 의 Rgb::ramp(OKLab) 방식을 자바스크립트로 옮김.
- 라이선스: pixtuoid/LICENSE (MIT, Copyright (c) 2026 Ivan Wang)

## AI-office — https://github.com/cozyuj/AI-office
- 가져온 것: 도구 → 방 매핑과 말풍선 문구(lib/normalize.js의 describeTool), 타일 A* 길찾기(public/js/scene/pathfind.js)를 src/office.js 에 옮겨 씀.
- 라이선스: ai-office/LICENSE (MIT, Copyright (c) 2026 cozyuj)
