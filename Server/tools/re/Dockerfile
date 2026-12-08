# 4LEAF 클라이언트 정적 분석 도구 이미지 (pefile + capstone + upx)
FROM python:3.12-alpine
RUN apk add --no-cache upx && pip install --no-cache-dir pefile capstone
WORKDIR /work
