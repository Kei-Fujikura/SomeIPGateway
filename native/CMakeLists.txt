cmake_minimum_required(VERSION 3.20)
project(InteropFixture LANGUAGES CXX)
add_executable(InteropFixture Fixture.cpp)
target_compile_features(InteropFixture PRIVATE cxx_std_17)
target_include_directories(InteropFixture PRIVATE "${DEPS}/vsomeip/interface" "${DEPS}/boost_1_85_0")
target_compile_definitions(InteropFixture PRIVATE BOOST_ALL_NO_LIB _WIN32_WINNT=0x0600)
target_link_libraries(InteropFixture PRIVATE "${DEPS}/build/Release/vsomeip3.lib")

