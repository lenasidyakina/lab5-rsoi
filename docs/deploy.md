# Деплой в Kubernetes

Как это работает:

1. На push в `master` (и на PR в `master`) CI собирает сервисы, прогоняет unit-тесты.
2. Образы публикуются в Docker Hub: `docker.io/<DOCKERHUB_USERNAME>/<service>-service:<commit SHA>`.
3. CI ставит в namespace `test` Postgres ([k8s/postgres](../k8s/postgres)) и Keycloak ([k8s/keycloak](../k8s/keycloak)), затем каждый сервис одним и тем же
   чартом [k8s/service](../k8s/service) со своим файлом параметров из [k8s/values](../k8s/values).
4. Наружу через Ingress публикуются Gateway и realm Keycloak (`/realms/hotels`). Тесты
   ([scripts/test-script.sh](../scripts/test-script.sh)) получают токен в Keycloak и ходят с ним на Gateway.

| Release | Чарт | Порт | Параметры |
|---|---|---|---|
| `postgres` | `k8s/postgres` | 5432 | один экземпляр, базы `reservations`, `payments`, `loyalties`, пользователь `program` |
| `keycloak` | `k8s/keycloak` | 8090 | Identity Provider, realm из [realm.json](../k8s/keycloak/realm.json), Ingress `/realms/hotels` |
| `reservation` | `k8s/service` | 8070 | [values/reservation.yaml](../k8s/values/reservation.yaml) |
| `payment` | `k8s/service` | 8060 | [values/payment.yaml](../k8s/values/payment.yaml) |
| `loyalty` | `k8s/service` | 8050 | [values/loyalty.yaml](../k8s/values/loyalty.yaml) |
| `gateway` | `k8s/service` | 8080 | [values/gateway.yaml](../k8s/values/gateway.yaml), Ingress |

У каждого сервиса liveness и readiness probe на `GET /manage/health`.
Таблицы и тестовые данные сервисы создают сами при старте (`DbInitializer`, `EnsureCreated`).
Строки подключения и адреса сервисов передаются через env (`ConnectionStrings__Default`, `Services__*`).

## Авторизация

- Identity Provider: Keycloak, realm `hotels`. Токен выдаётся по Resource Owner Password flow
  (`client_id`, `client_secret`, `username`, `password`), живёт час.
- Каждый сервис сам проверяет JWT по JWKs (подпись, `iss`, `aud`, `exp`); ключи читает у провайдера при старте и
  кэширует. Общий код: [src/Auth](../src/Auth). Без токена или с неверным токеном ответ 401, открыт только
  `/manage/health`.
- Gateway передаёт токен пользователя дальше в заголовке `Authorization`. Имя пользователя берётся из claim
  `preferred_username`, заголовка `X-User-Name` больше нет.
- Отложенный запрос (очередь повторов) уходит с токеном того, кто его создал. Если токен к этому времени истёк,
  запрос удаляется из очереди с ошибкой в логе.
- Настройки: `Auth__Authority` (issuer), `Auth__Audience`, `Auth__UsernameClaim`, `Auth__ClockSkew`.
- Пользователь и секрет клиента в `realm.json` тестовые. Данные Keycloak хранит в поде: после перезапуска realm
  импортируется заново, выданные ранее токены перестают действовать.

## Один раз настроить

Нужны `kubectl` и `helm` на своей машине.

### 1. Кластер

Создать Managed Kubernetes в любом облаке (Yandex Cloud, Selectel, VK Cloud, DigitalOcean и т.п.):
2–3 worker-ноды по 2 GB / 1 CPU, публичный адрес у API. Скачать kubeconfig по инструкции провайдера
и проверить:

```bash
kubectl get nodes
```

Должен быть StorageClass по умолчанию (для диска Postgres), у managed-кластеров он есть: `kubectl get storageclass`.

### 2. Ingress Controller

```bash
helm upgrade --install traefik traefik --repo https://traefik.github.io/charts \
  --namespace traefik --create-namespace --wait
kubectl get service -n traefik traefik   # ждать EXTERNAL-IP
```

Чарт `k8s/service` по умолчанию использует класс `traefik` (ingress-nginx в 2026 году переведён в архив).
Для другого контроллера передайте его класс: `--set ingress.className=<класс>`, имя показывает `kubectl get ingressclass`.

### 3. Namespace и доступ для CI

kubeconfig от провайдера обычно получает токен через его CLI (`yc`, `gcloud`, ...), которого нет в CI.
Поэтому CI ходит в кластер от ServiceAccount с правами только на namespace `test`:

```bash
kubectl create namespace test
kubectl create serviceaccount ci -n test
kubectl create rolebinding ci-admin -n test --clusterrole=admin --serviceaccount=test:ci
kubectl apply -f - <<EOF
apiVersion: v1
kind: Secret
metadata:
  name: ci-token
  namespace: test
  annotations:
    kubernetes.io/service-account.name: ci
type: kubernetes.io/service-account-token
EOF

SERVER=$(kubectl config view --minify -o jsonpath='{.clusters[0].cluster.server}')
CA=$(kubectl get secret ci-token -n test -o jsonpath='{.data.ca\.crt}')
TOKEN=$(kubectl get secret ci-token -n test -o jsonpath='{.data.token}' | base64 -d)
cat > ci-kubeconfig <<EOF
apiVersion: v1
kind: Config
clusters:
  - name: cluster
    cluster:
      server: $SERVER
      certificate-authority-data: $CA
users:
  - name: ci
    user:
      token: $TOKEN
contexts:
  - name: ci
    context:
      cluster: cluster
      user: ci
      namespace: test
current-context: ci
EOF
KUBECONFIG=ci-kubeconfig kubectl get pods   # проверка: No resources found
base64 -w0 ci-kubeconfig                     # это значение секрета KUBE_CONFIG
```

Файл `ci-kubeconfig` после этого удалить, в репозиторий его не класть.

### 4. Docker Hub

В Docker Hub: *Account settings → Personal access tokens → Generate*, права Read & Write.
Репозитории создаются при первом push. Они должны быть публичными (по умолчанию так), иначе кластеру
нужен imagePullSecret.

### 5. Секреты и переменные GitHub

*Settings → Secrets and variables → Actions*:

| Тип | Имя | Значение |
|---|---|---|
| Secret | `DOCKERHUB_USERNAME` | логин Docker Hub |
| Secret | `DOCKERHUB_TOKEN` | токен из шага 4 |
| Secret | `KUBE_CONFIG` | base64 kubeconfig из шага 3 |
| Variable | `GATEWAY_URL` | необязательно: `http://<EXTERNAL-IP>`; без неё CI берёт адрес из Ingress `gateway` |

CI подставляет `GATEWAY_URL` в `serviceUrl` и `identityProviderUrl` файла
[scripts/environment.json](../scripts/environment.json) перед тестами; в репозитории там адреса для локального запуска.

После этого каждый push в `master` собирает, деплоит и тестирует свой коммит.

## Деплой руками

```bash
REGISTRY=docker.io/<DOCKERHUB_USERNAME>
TAG=<commit SHA или latest>
helm upgrade --install postgres k8s/postgres -n test --wait
helm upgrade --install keycloak k8s/keycloak -n test --wait
for service in reservation payment loyalty gateway; do
  helm upgrade --install "$service" k8s/service -n test -f "k8s/values/$service.yaml" \
    --set image.registry="$REGISTRY" --set image.tag="$TAG" --wait
done
curl -i "http://<EXTERNAL-IP>/api/v1/hotels?page=1&size=10"   # без токена: 401
```

Образы с тегом `latest` собираются так (сборка .NET идёт внутри Dockerfile):

```bash
docker login
DOCKER_REGISTRY=docker.io/<DOCKERHUB_USERNAME> docker compose build --push
```

## Тесты

Из корня репозитория, нужны `node` и `newman`:

```bash
# локально; для кластера передать вторым аргументом копию scripts/environment.json с адресами http://<EXTERNAL-IP>
./scripts/test-script.sh v2
```

Коллекция в `v2/postman` остаётся как в шаблоне. Скрипт запускает её копию, где в запросе токена исправлены
имена `client_id`/`client_secret` и путь под Keycloak.

## Локально

`docker compose up` по-прежнему поднимает всё локально (Postgres на 5433, сервисы на портах 8050–8080, Keycloak на 8090).
