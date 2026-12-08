# 4LEAF 로컬 에뮬레이터 서버 (Linux 컨테이너)
# 빌드 컨텍스트는 저장소 루트(E:\4LEAF)여야 한다: DBInfo.pak 을 이미지에 넣기 위해서다.
#   docker build -f Server/Dockerfile -t fourleaf-server:local .
#   docker run --rm fourleaf-server:local --test        # 통합 셀프 테스트
#   docker run -d -p 127.0.0.1:33000:33000 -v fourleaf-data:/data fourleaf-server:local

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Server/FourLeafServer.csproj Server/
RUN dotnet restore Server/FourLeafServer.csproj
COPY Server/ Server/
RUN dotnet publish Server/FourLeafServer.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
RUN apt-get update \
 && apt-get install -y --no-install-recommends libsqlite3-0 \
 && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
COPY DBInfo.pak /client/DBInfo.pak
ENV FOURLEAF_BIND=0.0.0.0 \
    FOURLEAF_PORT=33000 \
    FOURLEAF_DB=/data/4leaf.db \
    FOURLEAF_CLIENT_DIR=/client
VOLUME /data
EXPOSE 33000
ENTRYPOINT ["dotnet", "FourLeafServer.dll"]
