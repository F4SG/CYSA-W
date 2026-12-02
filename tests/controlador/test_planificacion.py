from datetime import datetime,timedelta,timezone
from copy import deepcopy
import importlib.util
import subprocess
from uuid import UUID
from xml.etree.ElementTree import parse
import pytest
from operacion.planes import proponer,validar,minimo_peatonal,huella

def demanda(n=60,e=60,micros=False):
    t=datetime(2026,11,20,tzinfo=timezone.utc)
    return [dict(interseccion='DEMO_INT_01',acceso=a,carril=a+'_0',clase='micro' if micros and a in ('N','S') else 'auto',
                 cantidad=q,inicio=t,fin=t+timedelta(seconds=600),prueba=True)
            for a,q in [('N',n),('S',n),('E',e),('W',e)]]

def test_webster_genera_plan_ejecutable_y_no_acorta_peatones():
    p=proponer(demanda());cruce,plan=validar(p)
    assert sum(f.duracion_s for f in plan.fases if f.peatonal)>=minimo_peatonal('NS')
    original=huella(p);p['verdes']['NS']+=1;assert huella(p)!=original

@pytest.mark.parametrize('bad',[float('nan'),float('inf'),0,-1,True,1000])
def test_tiempos_inseguros_no_se_convierten_en_plan(bad):
    p=proponer(demanda());p['verdes']['NS']=bad
    with pytest.raises(ValueError):validar(p)

def test_no_acepta_conteos_fuera_del_banco():
    filas = demanda()
    filas[0]['prueba'] = False
    with pytest.raises(ValueError):proponer(filas)


def test_micros_integran_la_demanda_sin_modo_de_prioridad():
    filas = demanda(20,20,True)
    plan = proponer(filas)
    assert plan['modo'] == 'webster' and plan['grupo_prioridad'] is None
    assert 'extension_micro_s' not in plan
    with pytest.raises(ValueError, match='Modo inválido'):
        proponer(filas, 'micros', 'NS')
    with pytest.raises(ValueError, match='fuera del alcance'):
        validar({**plan, 'modo': 'micros'})


@pytest.mark.parametrize('demora_acceso, aprobada', [(115, True), (115.0005, False)])
def test_webster_no_exige_mejora_global_y_limita_empeoramiento_por_acceso(monkeypatch, demora_acceso, aprobada):
    from operacion import simular

    resultados = iter([({'total': 100, 'N': 100}, 240, None, 1200),
                       ({'total': 95, 'N': demora_acceso}, 240, None, 1200)])
    monkeypatch.setattr(simular, '_ejecutar', lambda *args: next(resultados))
    filas = demanda()
    evaluacion = simular.evaluar(filas, proponer(filas))
    assert evaluacion['mejora_porcentaje'] == 5
    assert evaluacion['aprobada'] is aprobada


@pytest.mark.skipif(importlib.util.find_spec('sumolib') is None,reason='SUMO no instalado')
def test_sumo_real_completa_demanda_y_mide_reduccion_sin_perjudicar_accesos():
    from operacion.simular import evaluar
    r=demanda();p=proponer(r);v=evaluar(r,p)
    assert v['sumo_real'] and v['aprobada'] and v['mejora_porcentaje']>=10
    assert v['duracion_s'] > 0 and v['semilla'] == 42
    assert v['vehiculos']==240 and v['huella_plan']==huella(p)
    assert all(v['candidato'][a]<=v['referencia'][a]*1.15+.001 for a in ('N','S','E','W'))


@pytest.mark.skipif(importlib.util.find_spec('sumolib') is None, reason='SUMO no instalado')
def test_propuesta_del_panel_reproduce_ambas_corridas_guardadas(tmp_path, monkeypatch):
    from fastapi.testclient import TestClient
    from app.auth import principal
    from operacion import api, generar
    from operacion.reproduccion import config_reproduccion
    from operacion.servidor import create_app
    from sumo_base import binary

    class Store:
        def guardar(self, id, documento, validacion, origen, usuario):
            self.plan = dict(id=id, documento=documento, validacion=validacion, origen=origen)
            return self.plan

        def obtener(self, id):
            return self.plan if id == self.plan['id'] else None

    class Identity:
        def verify(self, claims, allowed):
            pass

    class Gui:
        def wait(self, timeout):
            raise subprocess.TimeoutExpired('sumo-gui', timeout)

    launched = []

    def abrir(config, seed):
        launched.append((config, seed))
        return Gui()

    monkeypatch.setenv('CYSA_INSTALACION_DIR', str(tmp_path))
    monkeypatch.setenv('CYSA_CONTROL_ENABLED', 'true')
    monkeypatch.setattr(generar, 'configuracion_aprobada', lambda: None)
    monkeypatch.setattr(api, 'abrir_sumo', abrir)
    app = create_app(store=Store(), directory=Identity(), worker=False)
    client = TestClient(app)
    app.dependency_overrides[principal] = lambda: {'sub': 'prueba', 'realm_access': {'roles': ['operador']}}
    response = client.post('/api/operacion/planes', json=dict(nombre='Caso de prueba',
        norte=60, sur=60, este=60, oeste=60, minutos=10, verde_ns=15, verde_eo=15, primero='NS'))
    assert response.status_code == 201, response.text
    saved = response.json()
    validation = saved['validacion']
    url = f"/api/operacion/planes/{saved['id']}/sumo"
    plan_url = url.removesuffix('/sumo')
    assert validation['aprobada']
    assert client.get(plan_url).json()['sumo_reproduccion_disponible'] is True
    assert client.post(f'{url}/otro').status_code == 422
    for case, metric in [('fijo', 'referencia'), ('propuesta', 'candidato')]:
        config = config_reproduccion(UUID(saved['id']), case)
        assert client.post(f'{url}/{case}').status_code == 202
        assert launched[-1] == (config, validation['semilla'])
        output = tmp_path / f'{case}.xml'
        subprocess.run([binary('sumo'), '-c', str(config), '--seed', str(validation['semilla']),
                        '--tripinfo-output', str(output), '--no-step-log', 'true'], check=True)
        steps = parse(output).getroot().findall('tripinfo')
        assert len(steps) == validation['vehiculos']
        assert sum(float(step.attrib['timeLoss']) for step in steps) / len(steps) == pytest.approx(validation[metric]['total'])
    config_reproduccion(UUID(saved['id']), 'fijo').unlink()
    assert client.get(plan_url).json()['sumo_reproduccion_disponible'] is False
    assert client.post(f'{url}/fijo').status_code == 404
    app.dependency_overrides.clear()
    assert client.post(f'{url}/fijo').status_code == 401

def test_configuracion_aprobada_viaja_en_el_documento_ejecutable():
    from operacion.planes import TIEMPOS
    config = dict(id=7, version=2, tiempos={**TIEMPOS,'verde_min_s':18,'ambar_s':4})
    p = proponer(demanda(), configuracion=config)
    _, plan = validar(p)
    assert p['configuracion_id'] == 7 and p['configuracion_version'] == 2
    assert plan.verde_min_s == 18
    assert all(f.duracion_s == 4 for f in plan.fases if 'Y' in f.luces)

@pytest.mark.skipif(importlib.util.find_spec('sumolib') is None,reason='SUMO no instalado')
def test_sumo_emergencia_incluye_retorno_y_despeje():
    from operacion.simular import evaluar
    r = demanda()
    v = evaluar(r, proponer(r,'emergencia','EO'))
    assert v['cruce_peatonal_sumo']
    sin = v['prioridad_emergencia']['sin_despeje']
    con = v['prioridad_emergencia']['con_despeje']
    assert sin['demora_s'] <= 10 and sin['retorno_s'] > sin['verde_s']
    assert con['verde_s'] >= 81.667 and con['retorno_s'] > con['verde_s']
