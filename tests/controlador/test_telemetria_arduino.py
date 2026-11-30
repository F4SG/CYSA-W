import json
from dataclasses import replace
from datetime import datetime, timedelta, timezone
from pathlib import Path
from uuid import uuid4

import pytest
from fastapi.testclient import TestClient
from app.auth import principal

from cysa_controlador.centro import CentroSimulado
from cysa_controlador.controlador import ControladorEmulado
from cysa_controlador.mmu import MMUSimulada
from cysa_controlador.run import cargar_config, ejecutar
from cysa_controlador.telemetria import TelemetriaArduino, ruta_corte
from operacion.arduino import estado_arduino
from operacion.servidor import create_app
from operacion.entorno import identidad_interna


def test_identidad_interna_evitar_ipv6_sin_cambiar_issuer_o_https():
    assert identidad_interna('http://localhost:18080') == 'http://127.0.0.1:18080'
    for issuer in ('https://localhost:18080', 'http://keycloak:8080', 'https://identity.example.com'):
        assert identidad_interna(issuer) == issuer


def test_telemetria_registra_luces_y_sesion_y_falla(tmp_path):
    _, cruce, centro, local = cargar_config(Path(__file__).parents[2]/'controlador/config/demo_int_01.yaml')
    ctrl = ControladorEmulado(cruce, centro, local, True, 0)
    output = tmp_path/'estado.json'
    reporter = TelemetriaArduino(output, 'COM3', 'session', reloj=lambda: 0)
    reporter(ctrl)
    data = json.loads(output.read_text())
    assert data['luces'] == {'NS': 'G', 'EO': 'R'}
    assert data['sesion'] == 'session' and data['puerto'] == 'COM3'
    ctrl.falla_mmu('FALLA:CONFLICTO', 0)
    reporter(ctrl)
    data = json.loads(output.read_text())
    assert data['fase_actual'] == 'INTERMITENTE' and data['luces'] is None


@pytest.mark.parametrize('age,active', [(0, True), (2, True), (4, False), (-2, False)])
def test_estado_viejo_o_futuro_no_acredita_conexion(tmp_path, age, active):
    now = datetime.now(timezone.utc)
    path = tmp_path/'estado.json'
    path.write_text(json.dumps({'timestamp': (now-timedelta(seconds=age)).isoformat()}))
    assert estado_arduino(path, now)['activo'] is active


def test_archivo_ausente_o_incompleto_no_acredita_conexion(tmp_path):
    path = tmp_path/'estado.json'
    assert estado_arduino(path) == {'activo': False}
    path.write_text('{')
    assert estado_arduino(path) == {'activo': False}


def test_telemetria_no_es_publica():
    app = create_app(store=object(), directory=object(), worker=False)
    response = TestClient(app).get('/api/banco/arduino')
    assert response.status_code == 401


def test_corte_del_panel_respeta_el_plazo_y_mantiene_el_plan_de_referencia(tmp_path):
    _, cruce, centro, local = cargar_config(Path(__file__).parents[2]/'controlador/config/demo_int_01.yaml')
    centro = replace(centro, plan_id='OP_' + uuid4().hex)
    sesion = uuid4().hex
    ctrl = ControladorEmulado(cruce, centro, local, True, 0)
    mmu = MMUSimulada(cruce)
    ahora = 0
    path = tmp_path/'arduino-estado.json'
    reporter = TelemetriaArduino(path, 'COM3', sesion, reloj=lambda: ahora)
    cut_file = ruta_corte(path, sesion)

    def avanzar(segundos):
        nonlocal ahora
        ahora = round(ahora + segundos, 6)
        if ahora == 46:
            cut_file.touch()
        assert not cruce.en_conflicto(ctrl.luces)

    enlace = CentroSimulado(0)
    ejecutar(ctrl, mmu, enlace, reloj=lambda: ahora, dormir=avanzar, duracion_s=150,
             telemetria=reporter, corte=reporter.cortar_centro)

    assert ctrl.historial == [(0, 'LOCAL_SEGURO', 'CENTRO'), (106.1, 'CENTRO', 'LOCAL_SEGURO')]
    data = json.loads(path.read_text())
    assert data['modo_controlador'] == data['plan_activo'] == 'LOCAL_SEGURO'
    assert data['corte']['plan'] == centro.plan_id
    assert data['corte']['restante_s'] == 0
    assert data['corte']['fase'] != data['fase_actual']
    assert mmu.reglas.falla is None
    next_session = TelemetriaArduino(path, 'COM3', uuid4().hex, reloj=lambda: ahora)
    assert not next_session.cortar_centro(ctrl, ahora, None)


def test_solo_operador_puede_cortar_la_sesion_fisica_con_recibo(tmp_path, monkeypatch):
    class Store:
        def obtener(self, id):
            assert id == plan
            return {'estado': 'autorizado', 'estado_envio': 'aplicado', 'documento': {'plan_id': board['plan_activo']}}

    class Identity:
        def verify(self, claims, allowed):
            pass

    monkeypatch.setenv('CYSA_INSTALACION_DIR', str(tmp_path))
    monkeypatch.setenv('CYSA_CONTROL_ENABLED', 'true')
    sesion, plan = uuid4(), uuid4()
    path = tmp_path/'infra/runtime/control/arduino-estado.json'
    path.parent.mkdir(parents=True)
    board = dict(timestamp=datetime.now(timezone.utc).isoformat(), sesion=sesion.hex, prueba=True,
                 simulado=False, corte_disponible=True, plan_activo='EJEMPLO_1_' + plan.hex)
    path.write_text(json.dumps(board))
    app = create_app(store=Store(), directory=Identity(), worker=False)
    client = TestClient(app)
    url = f'/api/banco/arduino/{sesion.hex}/desconectar'
    assert client.post(url).status_code == 401
    app.dependency_overrides[principal] = lambda: {'realm_access': {'roles': ['administrador']}}
    assert client.post(url).status_code == 403
    app.dependency_overrides[principal] = lambda: {'realm_access': {'roles': ['operador']}}
    assert client.post(url.replace(sesion.hex, uuid4().hex)).status_code == 409
    assert client.post(url).status_code == 202
    assert client.post(url).status_code == 202
    assert ruta_corte(path, sesion.hex).is_file()
